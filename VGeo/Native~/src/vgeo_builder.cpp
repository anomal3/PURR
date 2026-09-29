// VGeo offline builder: cluster DAG + hierarchy + page encoding.
//
// The DAG construction follows the scheme described in "A Deep Dive into Nanite Virtualized
// Geometry" (Karis, SIGGRAPH 2021) and is derived from meshoptimizer's demo/clusterlod.h
// (MIT, (c) Arseny Kapoulkine), extended with:
//   - material-pure clusters (one material slot per cluster, material seams protected),
//   - quantisation-before-simplification so encoded positions are bit-identical across clusters,
//   - deterministic multi-threading (per-group work in parallel, results merged in group order),
//   - page packing with parent dependencies for streaming, and the compressed cluster encoding.
#include "vgeo_builder.h"
#include "vg_format.h"
#include "meshoptimizer.h"

#include <algorithm>
#include <atomic>
#include <cfloat>
#include <chrono>
#include <climits>
#include <cmath>
#include <cstring>
#include <exception>
#include <functional>
#include <mutex>
#include <string>
#include <thread>
#include <unordered_map>
#include <vector>

using namespace unvg;

struct UnvgBuilder
{
	std::atomic<float> progress{0.f};
	std::atomic<bool> cancel{false};
	std::atomic<int32_t> status{UNVG_STATUS_IDLE};
	std::string error;
	UnvgBuildStats stats{};
	std::vector<uint8_t> blob;
};

namespace
{

struct BuildError
{
	std::string message;
};

struct Cancelled
{
};

using Clock = std::chrono::high_resolution_clock;

double msSince(Clock::time_point start)
{
	return std::chrono::duration<double, std::milli>(Clock::now() - start).count();
}

// Runs fn(i) for i in [0, count) on up to `threads` threads. Work distribution is dynamic but
// every index writes only its own output slot, so results are deterministic.
void parallelFor(size_t count, unsigned threads, UnvgBuilder* builder, const std::function<void(size_t)>& fn)
{
	if (count == 0)
		return;

	std::atomic<size_t> next{0};
	std::mutex errorLock;
	std::exception_ptr firstError;

	auto worker = [&]() {
		for (;;)
		{
			if (builder->cancel.load(std::memory_order_relaxed))
				return;

			size_t i = next.fetch_add(1);
			if (i >= count)
				return;

			try
			{
				fn(i);
			}
			catch (...)
			{
				std::lock_guard<std::mutex> lock(errorLock);
				if (!firstError)
					firstError = std::current_exception();
				next.store(count);
				return;
			}
		}
	};

	size_t workers = std::min<size_t>(threads, count);
	std::vector<std::thread> pool;
	pool.reserve(workers > 0 ? workers - 1 : 0);
	for (size_t t = 1; t < workers; ++t)
		pool.emplace_back(worker);
	worker();
	for (std::thread& t : pool)
		t.join();

	if (firstError)
		std::rethrow_exception(firstError);
	if (builder->cancel.load())
		throw Cancelled{};
}

// IEEE float -> half, round to nearest even; overflow -> inf, NaN kept (M11 extra UV streams).
static uint16_t floatToHalf(float value)
{
	uint32_t f;
	std::memcpy(&f, &value, 4);
	uint32_t sign = (f >> 16) & 0x8000u;
	int32_t exponent = int32_t((f >> 23) & 0xFF) - 127 + 15;
	uint32_t mantissa = f & 0x7FFFFFu;
	if (((f >> 23) & 0xFF) == 0xFF)
		return uint16_t(sign | 0x7C00u | (mantissa ? 0x200u : 0u));
	if (exponent >= 31)
		return uint16_t(sign | 0x7C00u);
	if (exponent <= 0)
	{
		if (exponent < -10)
			return uint16_t(sign);
		mantissa |= 0x800000u;
		uint32_t shift = uint32_t(14 - exponent);
		uint32_t half = mantissa >> shift;
		uint32_t rest = mantissa & ((1u << shift) - 1u), halfway = 1u << (shift - 1);
		if (rest > halfway || (rest == halfway && (half & 1u)))
			++half;
		return uint16_t(sign | half);
	}
	uint32_t half = sign | (uint32_t(exponent) << 10) | (mantissa >> 13);
	uint32_t rest = mantissa & 0x1FFFu;
	if (rest > 0x1000u || (rest == 0x1000u && (half & 1u)))
		++half; // may carry into the exponent: correct rounding up to inf
	return uint16_t(half);
}

struct Bounds
{
	float center[3];
	float radius;
	float error;
};

// Working mesh after material splitting, welding and quantisation.
struct WorkMesh
{
	size_t vertexCount = 0;
	std::vector<float> positions; // float3, dequantised (exactly representable encoded positions)
	std::vector<int32_t> qpos;    // int3
	std::vector<float> normals;   // float3, unit
	std::vector<float> tangents;  // float4 (optional)
	std::vector<int32_t> quv0;    // int2
	std::vector<int32_t> quv1;    // int2 (optional)
	std::vector<uint32_t> colors; // rgba8 (optional)
	std::vector<uint16_t> extraUv; // 12 halves per vertex: uv0.zw, uv1.zw, uv2.xyzw, uv3.xyzw (optional, M11)
	std::vector<uint8_t> material;
	std::vector<unsigned int> indices;

	std::vector<float> attributes; // simplification attributes, attributeStride floats per vertex
	size_t attributeStride = 0;
	size_t attributeCount = 0; // weighted attributes (prefix of the stride)
	float attributeWeights[16] = {};
	unsigned int protectMask = 0;

	std::vector<unsigned int> remap; // position-only remap (vertex -> canonical vertex with same position)
	std::vector<unsigned char> userLock; // M8: vertices locked by the caller (every vertex at a locked position)

	bool hasTangents = false;
	bool hasUv1 = false;
	bool hasColors = false;
	bool hasExtraUv = false;
	int32_t positionPrecision = 0;
	int32_t positionPrecisionXZ = 0; // equals positionPrecision unless the caller asked for a separate xz grid
	bool separateXZ = false;
	uint32_t uvPrecision = 0;
	float aabbMin[3] = {};
	float aabbMax[3] = {};
	uint32_t materialCount = 1;
};

struct Cluster
{
	std::vector<unsigned int> indices; // global vertex indices
	size_t vertexCount = 0;
	int group = -1;   // group this cluster is a member of
	int refined = -1; // group this cluster was produced from (-1 = source geometry)
	uint8_t material = 0;
	Bounds bounds{};  // LOD bounds: for refined clusters the group-merged bounds of `refined`
};

struct GroupRec
{
	int depth = 0;
	Bounds simplified{}; // error of clusters produced from this group (FLT_MAX = terminal)
	std::vector<int> clusters;
	bool terminal = false;
};

// ---------------------------------------------------------------------------------------------
// Preparation
// ---------------------------------------------------------------------------------------------

inline int32_t quantize(float v, float scale)
{
	return int32_t(std::floor(double(v) * double(scale) + 0.5));
}

inline uint32_t packColor(const float* c)
{
	uint32_t r = 0;
	for (int i = 0; i < 4; ++i)
	{
		float v = std::min(std::max(c[i], 0.f), 1.f);
		r |= uint32_t(v * 255.f + 0.5f) << (i * 8);
	}
	return r;
}

WorkMesh prepareMesh(const UnvgMeshInput& in, const UnvgBuildSettings& s, UnvgBuildStats& stats)
{
	if (!in.positions || !in.normals || !in.indices)
		throw BuildError{"positions, normals and indices are required"};
	if (in.vertexCount == 0 || in.indexCount < 3 || in.indexCount % 3 != 0)
		throw BuildError{"invalid vertex/index count"};
	if (in.materialCount > 256)
		throw BuildError{"at most 256 material slots are supported per mesh"};

	const size_t triCount = in.indexCount / 3;
	stats.sourceTriangles = uint32_t(triCount);
	stats.sourceVertices = in.vertexCount;

	for (size_t i = 0; i < in.indexCount; ++i)
		if (in.indices[i] >= in.vertexCount)
			throw BuildError{"index out of range"};

	const bool keepTangents = in.tangents && (s.flags & UNVG_BUILD_KEEP_TANGENTS);
	const bool keepUv1 = in.uv1 && (s.flags & UNVG_BUILD_KEEP_UV1);
	const bool keepExtraUv = in.extraUv && (s.flags & UNVG_BUILD_KEEP_EXTRA_UV);
	bool keepColors = in.colors && (s.flags & UNVG_BUILD_KEEP_COLORS);
	if (keepColors)
	{
		// Drop an all-white color stream: it is the Unity default and costs 32 bits per vertex.
		bool allWhite = true;
		for (size_t v = 0; v < in.vertexCount && allWhite; ++v)
			allWhite = packColor(&in.colors[v * 4]) == 0xFFFFFFFFu;
		keepColors = !allWhite;
	}

	// 1. Split vertices shared between material slots so every vertex has exactly one material.
	//    Triangle material then equals the material of any of its vertices.
	std::vector<unsigned int> splitSource; // new vertex -> source vertex
	std::vector<uint8_t> splitMaterial;
	std::vector<unsigned int> splitIndices;
	splitIndices.reserve(in.indexCount);
	splitSource.reserve(in.vertexCount);
	{
		std::vector<int> firstMaterial(in.vertexCount, -1);
		std::vector<unsigned int> firstIndex(in.vertexCount, 0);
		std::unordered_map<uint64_t, unsigned int> extra;

		for (size_t t = 0; t < triCount; ++t)
		{
			unsigned int a = in.indices[t * 3 + 0], b = in.indices[t * 3 + 1], c = in.indices[t * 3 + 2];
			if (a == b || b == c || a == c)
				continue; // index-degenerate

			const float* pa = &in.positions[a * 3];
			const float* pb = &in.positions[b * 3];
			const float* pc = &in.positions[c * 3];
			bool finite = true;
			for (int k = 0; k < 3; ++k)
				finite = finite && std::isfinite(pa[k]) && std::isfinite(pb[k]) && std::isfinite(pc[k]);
			if (!finite)
				continue;

			uint32_t m = in.triangleMaterial ? std::min<uint32_t>(in.triangleMaterial[t], 255u) : 0u;

			for (int k = 0; k < 3; ++k)
			{
				unsigned int v = in.indices[t * 3 + k];
				unsigned int nv;
				if (firstMaterial[v] < 0)
				{
					firstMaterial[v] = int(m);
					nv = firstIndex[v] = unsigned(splitSource.size());
					splitSource.push_back(v);
					splitMaterial.push_back(uint8_t(m));
				}
				else if (uint32_t(firstMaterial[v]) == m)
				{
					nv = firstIndex[v];
				}
				else
				{
					uint64_t key = (uint64_t(v) << 8) | m;
					auto it = extra.find(key);
					if (it == extra.end())
					{
						nv = unsigned(splitSource.size());
						extra.emplace(key, nv);
						splitSource.push_back(v);
						splitMaterial.push_back(uint8_t(m));
					}
					else
						nv = it->second;
				}
				splitIndices.push_back(nv);
			}
		}
	}

	if (splitIndices.empty())
		throw BuildError{"mesh has no valid triangles"};

	const size_t splitCount = splitSource.size();

	// 2. Quantisation grid. Positions are snapped *before* simplification so every encoded
	//    vertex is exactly representable and shared boundary vertices are bit-identical.
	WorkMesh m;
	m.hasTangents = keepTangents;
	m.hasUv1 = keepUv1;
	m.hasColors = keepColors;
	m.hasExtraUv = keepExtraUv;
	m.materialCount = std::max<uint32_t>(1, in.materialCount);

	float mn[3] = {FLT_MAX, FLT_MAX, FLT_MAX}, mx[3] = {-FLT_MAX, -FLT_MAX, -FLT_MAX};
	for (size_t i = 0; i < splitCount; ++i)
		for (int k = 0; k < 3; ++k)
		{
			float p = in.positions[splitSource[i] * 3 + k];
			mn[k] = std::min(mn[k], p);
			mx[k] = std::max(mx[k], p);
		}
	memcpy(m.aabbMin, mn, sizeof(mn));
	memcpy(m.aabbMax, mx, sizeof(mx));

	float extent = std::max(std::max(mx[0] - mn[0], mx[1] - mn[1]), std::max(mx[2] - mn[2], 1e-6f));
	float maxAbs = 0.f;
	for (int k = 0; k < 3; ++k)
		maxAbs = std::max(maxAbs, std::max(std::fabs(mn[k]), std::fabs(mx[k])));

	int precision = s.positionPrecision;
	if (precision == INT32_MIN)
		precision = int(std::ceil(std::log2(32768.0 / extent))); // ~2^15 steps across the largest extent
	// keep |q| < 2^30 so cluster ranges fit comfortably in 31 bits
	int maxPrecision = int(std::floor(std::log2(double(1 << 30) / std::max(maxAbs, 1e-6f))));
	precision = std::min(std::max(precision, -20), std::min(maxPrecision, 30));
	m.positionPrecision = precision;
	int precisionXZ = precision;
	if (s.positionPrecisionXZ != INT32_MIN && s.positionPrecisionXZ != precision)
	{
		precisionXZ = std::min(std::max(s.positionPrecisionXZ, -20), std::min(maxPrecision, 30));
		m.separateXZ = precisionXZ != precision;
	}
	m.positionPrecisionXZ = precisionXZ;
	const float posScale[3] = {std::ldexp(1.f, precisionXZ), std::ldexp(1.f, precision), std::ldexp(1.f, precisionXZ)};
	const float posStep[3] = {std::ldexp(1.f, -precisionXZ), std::ldexp(1.f, -precision), std::ldexp(1.f, -precisionXZ)};

	m.uvPrecision = std::min<uint32_t>(std::max<uint32_t>(s.uvPrecision, 4u), 20u);
	const float uvScale = std::ldexp(1.f, int(m.uvPrecision));

	// 3. Build split streams, then weld exact duplicates (after quantisation, so near-identical
	//    vertices that encode identically are merged too).
	std::vector<int32_t> qpos(splitCount * 3);
	std::vector<float> nrm(splitCount * 3);
	std::vector<float> tan(keepTangents ? splitCount * 4 : 0);
	std::vector<int32_t> quv0(splitCount * 2, 0);
	std::vector<int32_t> quv1(keepUv1 ? splitCount * 2 : 0);
	std::vector<uint32_t> col(keepColors ? splitCount : 0);
	std::vector<uint16_t> extra(keepExtraUv ? splitCount * 12 : 0);

	for (size_t i = 0; i < splitCount; ++i)
	{
		unsigned int v = splitSource[i];
		for (int k = 0; k < 3; ++k)
			qpos[i * 3 + k] = quantize(in.positions[v * 3 + k], posScale[k]);

		float n[3] = {in.normals[v * 3 + 0], in.normals[v * 3 + 1], in.normals[v * 3 + 2]};
		float len = std::sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
		if (!(len > 1e-20f) || !std::isfinite(len))
			n[0] = 0.f, n[1] = 0.f, n[2] = 1.f, len = 1.f;
		for (int k = 0; k < 3; ++k)
			nrm[i * 3 + k] = n[k] / len;

		if (keepTangents)
		{
			float t[4] = {in.tangents[v * 4 + 0], in.tangents[v * 4 + 1], in.tangents[v * 4 + 2], in.tangents[v * 4 + 3]};
			float tl = std::sqrt(t[0] * t[0] + t[1] * t[1] + t[2] * t[2]);
			if (!(tl > 1e-20f) || !std::isfinite(tl))
				t[0] = 1.f, t[1] = 0.f, t[2] = 0.f, tl = 1.f;
			tan[i * 4 + 0] = t[0] / tl;
			tan[i * 4 + 1] = t[1] / tl;
			tan[i * 4 + 2] = t[2] / tl;
			tan[i * 4 + 3] = t[3] < 0.f ? -1.f : 1.f;
		}

		if (in.uv0)
		{
			quv0[i * 2 + 0] = quantize(in.uv0[v * 2 + 0], uvScale);
			quv0[i * 2 + 1] = quantize(in.uv0[v * 2 + 1], uvScale);
		}
		if (keepUv1)
		{
			quv1[i * 2 + 0] = quantize(in.uv1[v * 2 + 0], uvScale);
			quv1[i * 2 + 1] = quantize(in.uv1[v * 2 + 1], uvScale);
		}
		if (keepColors)
			col[i] = packColor(&in.colors[v * 4]);
		if (keepExtraUv)
			for (int k = 0; k < 12; ++k)
				extra[i * 12 + k] = floatToHalf(in.extraUv[v * 12 + k]);
	}

	std::vector<meshopt_Stream> streams;
	streams.push_back({qpos.data(), sizeof(int32_t) * 3, sizeof(int32_t) * 3});
	streams.push_back({nrm.data(), sizeof(float) * 3, sizeof(float) * 3});
	streams.push_back({quv0.data(), sizeof(int32_t) * 2, sizeof(int32_t) * 2});
	streams.push_back({splitMaterial.data(), 1, 1});
	if (keepTangents)
		streams.push_back({tan.data(), sizeof(float) * 4, sizeof(float) * 4});
	if (keepUv1)
		streams.push_back({quv1.data(), sizeof(int32_t) * 2, sizeof(int32_t) * 2});
	if (keepColors)
		streams.push_back({col.data(), 4, 4});
	if (keepExtraUv)
		streams.push_back({extra.data(), sizeof(uint16_t) * 12, sizeof(uint16_t) * 12});

	std::vector<unsigned int> weldRemap(splitCount);
	size_t welded = meshopt_generateVertexRemapMulti(weldRemap.data(), splitIndices.data(), splitIndices.size(), splitCount, streams.data(), streams.size());

	m.vertexCount = welded;
	m.indices.resize(splitIndices.size());
	meshopt_remapIndexBuffer(m.indices.data(), splitIndices.data(), splitIndices.size(), weldRemap.data());

	m.qpos.resize(welded * 3);
	m.normals.resize(welded * 3);
	m.quv0.resize(welded * 2);
	m.material.resize(welded);
	meshopt_remapVertexBuffer(m.qpos.data(), qpos.data(), splitCount, sizeof(int32_t) * 3, weldRemap.data());
	meshopt_remapVertexBuffer(m.normals.data(), nrm.data(), splitCount, sizeof(float) * 3, weldRemap.data());
	meshopt_remapVertexBuffer(m.quv0.data(), quv0.data(), splitCount, sizeof(int32_t) * 2, weldRemap.data());
	meshopt_remapVertexBuffer(m.material.data(), splitMaterial.data(), splitCount, 1, weldRemap.data());
	if (keepTangents)
	{
		m.tangents.resize(welded * 4);
		meshopt_remapVertexBuffer(m.tangents.data(), tan.data(), splitCount, sizeof(float) * 4, weldRemap.data());
	}
	if (keepUv1)
	{
		m.quv1.resize(welded * 2);
		meshopt_remapVertexBuffer(m.quv1.data(), quv1.data(), splitCount, sizeof(int32_t) * 2, weldRemap.data());
	}
	if (keepColors)
	{
		m.colors.resize(welded);
		meshopt_remapVertexBuffer(m.colors.data(), col.data(), splitCount, 4, weldRemap.data());
	}
	if (keepExtraUv)
	{
		m.extraUv.resize(welded * 12);
		meshopt_remapVertexBuffer(m.extraUv.data(), extra.data(), splitCount, sizeof(uint16_t) * 12, weldRemap.data());
	}

	// Remove triangles that became degenerate after welding (identical quantised vertices).
	{
		size_t w = 0;
		for (size_t i = 0; i < m.indices.size(); i += 3)
		{
			unsigned int a = m.indices[i], b = m.indices[i + 1], c = m.indices[i + 2];
			if (a == b || b == c || a == c)
				continue;
			m.indices[w++] = a, m.indices[w++] = b, m.indices[w++] = c;
		}
		m.indices.resize(w);
		if (m.indices.empty())
			throw BuildError{"mesh collapsed to nothing after quantisation"};
	}

	stats.weldedVertices = uint32_t(welded);

	m.positions.resize(welded * 3);
	for (size_t i = 0; i < welded * 3; ++i)
		m.positions[i] = float(m.qpos[i]) * posStep[i % 3];

	// 4. Simplification attributes: [normal.xyz, uv0.xy, (color.rgba)] weighted, then
	//    [(uv1.xy), material] protect-only. Seams on normals/uvs/material are protected so hard
	//    edges, UV charts and material borders survive permissive simplification.
	size_t stride = 3 + 2 + (keepColors ? 4 : 0) + (keepUv1 ? 2 : 0) + 1;
	m.attributeStride = stride;
	m.attributes.resize(welded * stride);
	size_t idx = 0;
	for (int k = 0; k < 3; ++k)
		m.attributeWeights[idx++] = s.normalWeight;
	for (int k = 0; k < 2; ++k)
		m.attributeWeights[idx++] = s.uvWeight;
	if (keepColors)
		for (int k = 0; k < 4; ++k)
			m.attributeWeights[idx++] = s.colorWeight;
	m.attributeCount = idx;

	m.protectMask = 0x7u | (0x3u << 3); // normals, uv0
	size_t uv1Offset = 5 + (keepColors ? 4 : 0);
	if (keepUv1)
		m.protectMask |= 0x3u << uv1Offset;
	size_t matOffset = uv1Offset + (keepUv1 ? 2 : 0);
	m.protectMask |= 1u << matOffset;

	const float uvStep = 1.f / uvScale;
	for (size_t v = 0; v < welded; ++v)
	{
		float* a = &m.attributes[v * stride];
		a[0] = m.normals[v * 3 + 0];
		a[1] = m.normals[v * 3 + 1];
		a[2] = m.normals[v * 3 + 2];
		a[3] = float(m.quv0[v * 2 + 0]) * uvStep;
		a[4] = float(m.quv0[v * 2 + 1]) * uvStep;
		if (keepColors)
			for (int k = 0; k < 4; ++k)
				a[5 + k] = float((m.colors[v] >> (k * 8)) & 0xFF) / 255.f;
		if (keepUv1)
		{
			a[uv1Offset + 0] = float(m.quv1[v * 2 + 0]) * uvStep;
			a[uv1Offset + 1] = float(m.quv1[v * 2 + 1]) * uvStep;
		}
		a[matOffset] = float(m.material[v]);
	}

	m.remap.resize(welded);
	meshopt_generatePositionRemap(m.remap.data(), m.positions.data(), welded, sizeof(float) * 3);

	// caller locks: a welded vertex is locked when any of its source vertices is; every vertex
	// sharing its position is locked with it
	if (in.vertexLock)
	{
		std::vector<unsigned char> canonical(welded, 0);
		for (size_t i = 0; i < splitCount; ++i)
			if (in.vertexLock[splitSource[i]])
				canonical[m.remap[weldRemap[i]]] = 1;
		m.userLock.resize(welded);
		for (size_t v = 0; v < welded; ++v)
			m.userLock[v] = canonical[m.remap[v]];
	}

	return m;
}

// ---------------------------------------------------------------------------------------------
// DAG construction
// ---------------------------------------------------------------------------------------------

Bounds computeBounds(const WorkMesh& mesh, const std::vector<unsigned int>& indices, float error)
{
	meshopt_Bounds b = meshopt_computeClusterBounds(indices.data(), indices.size(), mesh.positions.data(), mesh.vertexCount, sizeof(float) * 3);
	Bounds r;
	r.center[0] = b.center[0];
	r.center[1] = b.center[1];
	r.center[2] = b.center[2];
	r.radius = b.radius;
	r.error = error;
	return r;
}

Bounds mergeBounds(const std::vector<Bounds>& bounds)
{
	meshopt_Bounds merged = meshopt_computeSphereBounds(&bounds[0].center[0], bounds.size(), sizeof(Bounds), &bounds[0].radius, sizeof(Bounds));
	Bounds r{};
	r.center[0] = merged.center[0];
	r.center[1] = merged.center[1];
	r.center[2] = merged.center[2];
	r.radius = merged.radius;
	r.error = 0.f;
	for (const Bounds& b : bounds)
		r.error = std::max(r.error, b.error);
	return r;
}

// Splits `indices` into material-pure meshlets.
std::vector<Cluster> clusterize(const UnvgBuildSettings& s, const WorkMesh& mesh, const unsigned int* indices, size_t indexCount)
{
	std::vector<Cluster> result;

	// bucket triangles by material, preserving order (deterministic)
	std::vector<std::vector<unsigned int>> perMaterial(mesh.materialCount);
	for (size_t i = 0; i < indexCount; i += 3)
	{
		uint8_t mat = mesh.material[indices[i]];
		if (mat >= perMaterial.size())
			perMaterial.resize(size_t(mat) + 1);
		perMaterial[mat].insert(perMaterial[mat].end(), indices + i, indices + i + 3);
	}

	const size_t minTriangles = std::max<size_t>(1, s.maxTriangles / 3);

	for (size_t mat = 0; mat < perMaterial.size(); ++mat)
	{
		const std::vector<unsigned int>& idx = perMaterial[mat];
		if (idx.empty())
			continue;

		size_t maxMeshlets = meshopt_buildMeshletsBound(idx.size(), s.maxVertices, minTriangles);
		std::vector<meshopt_Meshlet> meshlets(maxMeshlets);
		std::vector<unsigned int> meshletVertices(idx.size());
		std::vector<unsigned char> meshletTriangles(idx.size());

		meshlets.resize(meshopt_buildMeshletsFlex(meshlets.data(), meshletVertices.data(), meshletTriangles.data(), idx.data(), idx.size(),
		    mesh.positions.data(), mesh.vertexCount, sizeof(float) * 3, s.maxVertices, minTriangles, s.maxTriangles, 0.f, 2.0f));

		for (const meshopt_Meshlet& ml : meshlets)
		{
			meshopt_optimizeMeshletLevel(&meshletVertices[ml.vertex_offset], ml.vertex_count, &meshletTriangles[ml.triangle_offset], ml.triangle_count, 1);

			Cluster c;
			c.vertexCount = ml.vertex_count;
			c.material = uint8_t(mat);
			c.indices.resize(size_t(ml.triangle_count) * 3);
			for (size_t j = 0; j < c.indices.size(); ++j)
				c.indices[j] = meshletVertices[ml.vertex_offset + meshletTriangles[ml.triangle_offset + j]];
			result.push_back(std::move(c));
		}
	}

	return result;
}

std::vector<std::vector<int>> partition(const UnvgBuildSettings& s, const WorkMesh& mesh, const std::vector<Cluster>& clusters, const std::vector<int>& pending)
{
	if (pending.size() <= s.groupSize)
		return {pending};

	std::vector<unsigned int> clusterIndices;
	std::vector<unsigned int> clusterCounts(pending.size());
	size_t total = 0;
	for (int c : pending)
		total += clusters[c].indices.size();
	clusterIndices.reserve(total);

	for (size_t i = 0; i < pending.size(); ++i)
	{
		const Cluster& c = clusters[pending[i]];
		clusterCounts[i] = unsigned(c.indices.size());
		for (unsigned int v : c.indices)
			clusterIndices.push_back(mesh.remap[v]);
	}

	std::vector<unsigned int> part(pending.size());
	size_t partCount = meshopt_partitionClusters(part.data(), clusterIndices.data(), clusterIndices.size(), clusterCounts.data(), clusterCounts.size(),
	    mesh.positions.data(), mesh.vertexCount, sizeof(float) * 3, s.groupSize);

	// spatially sort partitions for locality in pages/hierarchy
	std::vector<float> point(partCount * 3, 0.f);
	for (size_t i = 0; i < pending.size(); ++i)
		memcpy(&point[part[i] * 3], clusters[pending[i]].bounds.center, sizeof(float) * 3);
	std::vector<unsigned int> order(partCount);
	meshopt_spatialSortRemap(order.data(), point.data(), partCount, sizeof(float) * 3);

	std::vector<std::vector<int>> groups(partCount);
	for (size_t i = 0; i < pending.size(); ++i)
		groups[order[part[i]]].push_back(pending[i]);

	groups.erase(std::remove_if(groups.begin(), groups.end(), [](const std::vector<int>& g) { return g.empty(); }), groups.end());
	return groups;
}

// Locks vertices shared between groups (bit 0) so group borders stay identical across levels.
void lockBoundary(std::vector<unsigned char>& locks, const std::vector<std::vector<int>>& groups, const std::vector<Cluster>& clusters, const WorkMesh& mesh)
{
	const unsigned char kSeen = 1 << 7;
	for (unsigned char& l : locks)
		l &= ~(meshopt_SimplifyVertex_Lock | kSeen);

	for (const std::vector<int>& group : groups)
	{
		for (int ci : group)
			for (unsigned int v : clusters[ci].indices)
			{
				unsigned int r = mesh.remap[v];
				locks[r] |= (locks[r] & kSeen) ? meshopt_SimplifyVertex_Lock : 0;
			}
		for (int ci : group)
			for (unsigned int v : clusters[ci].indices)
				locks[mesh.remap[v]] |= kSeen;
	}

	for (size_t i = 0; i < locks.size(); ++i)
	{
		unsigned int r = mesh.remap[i];
		unsigned char user = mesh.userLock.empty() || !mesh.userLock[i] ? 0 : meshopt_SimplifyVertex_Lock;
		locks[i] = ((locks[r] & meshopt_SimplifyVertex_Lock) | user) | (locks[i] & meshopt_SimplifyVertex_Protect);
	}
}

struct SloppyVertex
{
	float x, y, z;
	unsigned int id;
};

std::vector<unsigned int> simplifyGroup(const UnvgBuildSettings& s, const WorkMesh& mesh, const std::vector<unsigned int>& indices,
    const std::vector<unsigned char>& locks, size_t targetCount, float* error, bool* usedSloppy)
{
	*usedSloppy = false;
	if (targetCount > indices.size())
		return indices;

	std::vector<unsigned int> lod(indices.size());
	unsigned int options = meshopt_SimplifySparse | meshopt_SimplifyErrorAbsolute;
	if (s.flags & UNVG_BUILD_PERMISSIVE)
		options |= meshopt_SimplifyPermissive;
	if (s.flags & UNVG_BUILD_REGULARIZE)
		options |= meshopt_SimplifyRegularize;

	lod.resize(meshopt_simplifyWithAttributes(lod.data(), indices.data(), indices.size(), mesh.positions.data(), mesh.vertexCount, sizeof(float) * 3,
	    mesh.attributes.data(), mesh.attributeStride * sizeof(float), mesh.attributeWeights, mesh.attributeCount, locks.data(), targetCount, FLT_MAX, options, error));

	if (lod.size() > targetCount && (s.flags & UNVG_BUILD_SLOPPY_FALLBACK))
	{
		// sloppy simplification does not support sparsity; run it on a de-indexed subset
		std::vector<SloppyVertex> subset(indices.size());
		std::vector<unsigned char> subsetLocks(indices.size());
		std::vector<unsigned int> subsetIndices(indices.size());
		for (size_t i = 0; i < indices.size(); ++i)
		{
			unsigned int v = indices[i];
			subset[i] = {mesh.positions[v * 3 + 0], mesh.positions[v * 3 + 1], mesh.positions[v * 3 + 2], v};
			subsetLocks[i] = locks[v];
			subsetIndices[i] = unsigned(i);
		}

		float sloppyError = 0.f;
		std::vector<unsigned int> sloppy(indices.size());
		sloppy.resize(meshopt_simplifySloppy(sloppy.data(), subsetIndices.data(), subsetIndices.size(), &subset[0].x, subset.size(), sizeof(SloppyVertex),
		    subsetLocks.data(), targetCount, FLT_MAX, &sloppyError));
		sloppyError *= meshopt_simplifyScale(&subset[0].x, subset.size(), sizeof(SloppyVertex));

		// sloppy may map two corners of a triangle to the same source vertex; drop those
		std::vector<unsigned int> result;
		result.reserve(sloppy.size());
		for (size_t i = 0; i < sloppy.size(); i += 3)
		{
			unsigned int a = subset[sloppy[i]].id, b = subset[sloppy[i + 1]].id, c = subset[sloppy[i + 2]].id;
			if (a == b || b == c || a == c)
				continue;
			result.push_back(a), result.push_back(b), result.push_back(c);
		}

		if (result.size() < lod.size())
		{
			lod.swap(result);
			*error = sloppyError * 2.0f; // amplify: sloppy results degrade appearance more than the metric shows
			*usedSloppy = true;
		}
	}

	return lod;
}

struct Dag
{
	std::vector<Cluster> clusters;
	std::vector<GroupRec> groups;
	uint32_t stuckGroups = 0;
	int levelCount = 0;
};

Dag buildDag(UnvgBuilder* builder, const UnvgBuildSettings& s, const WorkMesh& mesh, unsigned threads)
{
	Dag dag;
	std::vector<Cluster>& clusters = dag.clusters;

	// initial clusterisation: split per material in parallel (materials are independent)
	{
		std::vector<std::vector<unsigned int>> perMaterial(mesh.materialCount);
		for (size_t i = 0; i < mesh.indices.size(); i += 3)
		{
			uint8_t mat = mesh.material[mesh.indices[i]];
			if (mat >= perMaterial.size())
				perMaterial.resize(size_t(mat) + 1);
			perMaterial[mat].insert(perMaterial[mat].end(), &mesh.indices[i], &mesh.indices[i] + 3);
		}

		// chunk large materials spatially so clusterisation parallelises for single-material meshes
		std::vector<std::vector<unsigned int>> chunks;
		const size_t chunkTriangles = 1u << 17;
		for (std::vector<unsigned int>& idx : perMaterial)
		{
			if (idx.empty())
				continue;
			size_t tris = idx.size() / 3;
			if (tris <= chunkTriangles || threads <= 1)
			{
				chunks.push_back(std::move(idx));
				continue;
			}
			std::vector<unsigned int> sorted(idx.size());
			meshopt_spatialSortTriangles(sorted.data(), idx.data(), idx.size(), mesh.positions.data(), mesh.vertexCount, sizeof(float) * 3);
			for (size_t t = 0; t < tris; t += chunkTriangles)
			{
				size_t end = std::min(tris, t + chunkTriangles);
				chunks.emplace_back(sorted.begin() + t * 3, sorted.begin() + end * 3);
			}
		}

		std::vector<std::vector<Cluster>> results(chunks.size());
		parallelFor(chunks.size(), threads, builder, [&](size_t i) { results[i] = clusterize(s, mesh, chunks[i].data(), chunks[i].size()); });
		for (std::vector<Cluster>& r : results)
			for (Cluster& c : r)
				clusters.push_back(std::move(c));

		const float sourceError = std::isfinite(s.sourceError) ? std::max(s.sourceError, 0.f) : 0.f;
		parallelFor(clusters.size(), threads, builder, [&](size_t i) { clusters[i].bounds = computeBounds(mesh, clusters[i].indices, sourceError); });
	}

	std::vector<int> pending(clusters.size());
	for (size_t i = 0; i < clusters.size(); ++i)
		pending[i] = int(i);

	std::vector<unsigned char> locks(mesh.vertexCount, 0);
	// protect vertices on attribute seams (position-coincident vertices with differing protected attributes)
	for (size_t i = 0; i < mesh.vertexCount; ++i)
	{
		unsigned int r = mesh.remap[i];
		if (r == i)
			continue;
		for (size_t j = 0; j < mesh.attributeStride; ++j)
			if ((mesh.protectMask & (1u << j)) && mesh.attributes[i * mesh.attributeStride + j] != mesh.attributes[r * mesh.attributeStride + j])
			{
				locks[i] |= meshopt_SimplifyVertex_Protect;
				locks[r] |= meshopt_SimplifyVertex_Protect;
				break;
			}
	}

	const double sourceTriangles = double(mesh.indices.size() / 3);
	double processedTriangles = 0;
	int depth = 0;

	struct GroupWork
	{
		std::vector<unsigned int> simplified;
		float error = 0.f;
		Bounds merged{};
		bool stuck = false;
		std::vector<Cluster> split;
	};

	while (pending.size() > 1)
	{
		std::vector<std::vector<int>> groups = partition(s, mesh, clusters, pending);
		pending.clear();

		lockBoundary(locks, groups, clusters, mesh);

		std::vector<GroupWork> work(groups.size());
		parallelFor(groups.size(), threads, builder, [&](size_t gi) {
			GroupWork& w = work[gi];
			const std::vector<int>& group = groups[gi];

			std::vector<unsigned int> merged;
			for (int ci : group)
				merged.insert(merged.end(), clusters[ci].indices.begin(), clusters[ci].indices.end());

			std::vector<Bounds> bounds;
			for (int ci : group)
				bounds.push_back(clusters[ci].bounds);
			w.merged = mergeBounds(bounds); // conservative + monotonic (never use the precise simplified bounds here)

			if (s.flags & UNVG_BUILD_NO_SIMPLIFY)
			{
				w.stuck = true; // M11: every group terminal: the source clusters are the only level
				return;
			}
			size_t target = size_t(double(merged.size() / 3) * s.simplifyRatio) * 3;
			bool sloppy = false;
			float error = 0.f;
			w.simplified = simplifyGroup(s, mesh, merged, locks, target, &error, &sloppy);

			if (w.simplified.size() > merged.size() * s.simplifyThreshold || w.simplified.empty())
			{
				w.stuck = true;
				return;
			}

			w.error = std::max(w.merged.error, error); // error monotonicity
			w.split = clusterize(s, mesh, w.simplified.data(), w.simplified.size());
		});

		// merge in group order (deterministic)
		for (size_t gi = 0; gi < groups.size(); ++gi)
		{
			GroupWork& w = work[gi];
			int groupId = int(dag.groups.size());

			GroupRec rec;
			rec.depth = depth;
			rec.clusters = groups[gi];
			rec.simplified = w.merged;
			rec.terminal = w.stuck;
			rec.simplified.error = w.stuck ? FLT_MAX : w.error;
			for (int ci : groups[gi])
				clusters[ci].group = groupId;
			dag.groups.push_back(std::move(rec));

			for (int ci : groups[gi])
				processedTriangles += double(clusters[ci].indices.size() / 3);

			if (w.stuck)
			{
				dag.stuckGroups++;
				continue;
			}

			Bounds lodBounds = w.merged;
			lodBounds.error = w.error;
			for (Cluster& c : w.split)
			{
				c.refined = groupId;
				c.bounds = lodBounds;
				clusters.push_back(std::move(c));
				pending.push_back(int(clusters.size()) - 1);
			}
		}

		depth++;
		// the DAG holds ~2x the source triangles; report progress against that
		builder->progress.store(0.1f + 0.7f * float(std::min(1.0, processedTriangles / (2.0 * sourceTriangles))));
	}

	if (!pending.empty())
	{
		GroupRec rec;
		rec.depth = depth;
		rec.clusters = pending;
		rec.terminal = true;
		rec.simplified = clusters[pending[0]].bounds;
		rec.simplified.error = FLT_MAX;
		clusters[pending[0]].group = int(dag.groups.size());
		dag.groups.push_back(std::move(rec));
		depth++;
	}

	dag.levelCount = depth;
	return dag;
}

// ---------------------------------------------------------------------------------------------
// Hierarchy (per-level BVH forest over groups, as in clodBuildHierarchy)
// ---------------------------------------------------------------------------------------------

Node mergeNodes(const std::vector<Node>& nodes, size_t offset, size_t count)
{
	std::vector<Bounds> b(count);
	for (size_t i = 0; i < count; ++i)
	{
		const Node& n = nodes[offset + i];
		b[i] = {{n.center[0], n.center[1], n.center[2]}, n.radius, n.error};
	}
	Bounds m = mergeBounds(b);
	Node r{};
	r.center[0] = m.center[0];
	r.center[1] = m.center[1];
	r.center[2] = m.center[2];
	r.radius = m.radius;
	r.error = m.error;
	r.childOffset = uint32_t(offset);
	r.childCount = uint32_t(count);
	r.group = -1;
	return r;
}

std::vector<Node> buildHierarchy(const std::vector<Group>& groups, size_t levelCount, size_t width)
{
	std::vector<Node> nodes(levelCount);
	std::vector<Node> row;
	std::vector<unsigned int> order;

	for (size_t level = 0; level < levelCount; ++level)
	{
		row.clear();
		for (size_t i = 0; i < groups.size(); ++i)
			if (groups[i].depth == level)
			{
				Node n{};
				memcpy(n.center, groups[i].center, sizeof(n.center));
				n.radius = groups[i].radius;
				n.error = groups[i].error;
				n.group = int32_t(i);
				row.push_back(n);
			}

		if (row.empty())
		{
			// empty level (possible when every group of a level got stuck earlier): an empty root
			Node n{};
			n.group = -1;
			n.childCount = 0;
			n.radius = 0.f;
			n.error = 0.f;
			nodes[level] = n;
			continue;
		}

		while (row.size() > 1)
		{
			size_t count = row.size();
			order.resize(count);
			meshopt_spatialClusterPoints(order.data(), row[0].center, count, sizeof(Node), width);

			size_t offset = nodes.size();
			for (size_t i = 0; i < count; ++i)
				nodes.push_back(row[order[i]]);

			row.clear();
			for (size_t i = 0; i < count; i += width)
				row.push_back(mergeNodes(nodes, offset + i, std::min(width, count - i)));
		}

		nodes[level] = row[0];
	}

	return nodes;
}

// ---------------------------------------------------------------------------------------------
// Encoding
// ---------------------------------------------------------------------------------------------

struct BitWriter
{
	std::vector<uint32_t> words;
	uint64_t bitPos = 0;

	void write(uint32_t value, uint32_t bits)
	{
		if (bits == 0)
			return;
		uint64_t v = uint64_t(value) & ((uint64_t(1) << bits) - 1);
		size_t word = size_t(bitPos >> 5);
		uint32_t shift = uint32_t(bitPos & 31);
		if (words.size() < word + 2)
			words.resize(word + 2, 0);
		uint64_t cur = uint64_t(words[word]) | (uint64_t(words[word + 1]) << 32);
		cur |= v << shift;
		words[word] = uint32_t(cur);
		words[word + 1] = uint32_t(cur >> 32);
		bitPos += bits;
	}

	size_t byteSize() const { return size_t((bitPos + 31) >> 5) * 4; }
};

inline uint32_t bitsFor(uint32_t range)
{
	uint32_t b = 0;
	while (b < 32 && (range >> b) != 0)
		++b;
	return b;
}

inline float signNotZero(float v) { return v >= 0.f ? 1.f : -1.f; }

// octahedral encoding into two unsigned `bits`-wide integers
void octEncode(const float* n, uint32_t bits, uint32_t& ox, uint32_t& oy)
{
	float l1 = std::fabs(n[0]) + std::fabs(n[1]) + std::fabs(n[2]);
	float x = n[0] / l1, y = n[1] / l1;
	if (n[2] < 0.f)
	{
		float tx = (1.f - std::fabs(y)) * signNotZero(x);
		float ty = (1.f - std::fabs(x)) * signNotZero(y);
		x = tx, y = ty;
	}
	float maxv = float((1u << bits) - 1);
	ox = uint32_t(std::floor((x * 0.5f + 0.5f) * maxv + 0.5f));
	oy = uint32_t(std::floor((y * 0.5f + 0.5f) * maxv + 0.5f));
}

// octahedral decode exactly as the GPU does it (VgOctDecode)
void octDecode(uint32_t ox, uint32_t oy, uint32_t bits, float n[3])
{
	float maxv = float((1u << bits) - 1);
	float fx = float(ox) / maxv * 2.f - 1.f;
	float fy = float(oy) / maxv * 2.f - 1.f;
	float x = fx, y = fy, z = 1.f - std::fabs(fx) - std::fabs(fy);
	if (z < 0.f)
	{
		x = (1.f - std::fabs(fy)) * (fx >= 0.f ? 1.f : -1.f);
		y = (1.f - std::fabs(fx)) * (fy >= 0.f ? 1.f : -1.f);
	}
	float l = std::sqrt(x * x + y * y + z * z);
	n[0] = x / l, n[1] = y / l, n[2] = z / l;
}

// Hemisphere of an octahedral code from the integers (|fx| + |fy| > 1), so encoder and decoder
// always agree on the tangent basis even where float rounding of z could differ.
inline bool octLowerHemisphere(uint32_t ox, uint32_t oy, uint32_t bits)
{
	int32_t m = int32_t((1u << bits) - 1);
	return std::abs(2 * int32_t(ox) - m) + std::abs(2 * int32_t(oy) - m) > m;
}

// Orthonormal basis around n (Duff et al. 2017) with the hemisphere given explicitly.
void tangentBasis(const float n[3], bool lower, float b1[3], float b2[3])
{
	float s = lower ? -1.f : 1.f;
	float a = -1.f / (s + n[2]);
	float b = n[0] * n[1] * a;
	b1[0] = 1.f + s * n[0] * n[0] * a, b1[1] = s * b, b1[2] = -s * n[0];
	b2[0] = b, b2[1] = s + n[1] * n[1] * a, b2[2] = -n[1];
}

const uint32_t kTangentAngleBits = 8;
const uint32_t kRootPageBytes = 32u << 10;

// Tangent as an angle around the decoded normal (kTangentAngleBits) in the basis above.
uint32_t encodeTangentAngle(const float* t, uint32_t ox, uint32_t oy, uint32_t normalBits)
{
	float n[3], b1[3], b2[3];
	octDecode(ox, oy, normalBits, n);
	tangentBasis(n, octLowerHemisphere(ox, oy, normalBits), b1, b2);
	float d = t[0] * n[0] + t[1] * n[1] + t[2] * n[2];
	float p[3] = {t[0] - n[0] * d, t[1] - n[1] * d, t[2] - n[2] * d};
	float x = p[0] * b1[0] + p[1] * b1[1] + p[2] * b1[2];
	float y = p[0] * b2[0] + p[1] * b2[1] + p[2] * b2[2];
	if (x * x + y * y < 1e-20f)
		return 0;
	const double steps = double(1u << kTangentAngleBits);
	int32_t q = int32_t(std::floor(std::atan2(double(y), double(x)) / (2.0 * 3.14159265358979323846) * steps + 0.5));
	return uint32_t(q) & ((1u << kTangentAngleBits) - 1);
}

// Cuthill-McKee order of a cluster's local vertices: breadth-first from a pseudo-peripheral vertex,
// neighbours by increasing degree. Keeps the index distances inside triangles small for the
// delta-coded index stream (measured on the 1.3M rock: 21 -> 13.5 bits per triangle).
std::vector<unsigned> cuthillMcKee(size_t vcount, const unsigned char* tris, size_t indexCount)
{
	std::vector<std::vector<unsigned>> adj(vcount);
	auto link = [&](unsigned a, unsigned b) {
		if (std::find(adj[a].begin(), adj[a].end(), b) == adj[a].end())
			adj[a].push_back(b);
	};
	for (size_t i = 0; i < indexCount; i += 3)
		for (int k = 0; k < 3; ++k)
		{
			unsigned a = tris[i + k], b = tris[i + (k + 1) % 3];
			link(a, b), link(b, a);
		}

	unsigned start = 0;
	for (unsigned v = 1; v < vcount; ++v)
		if (adj[v].size() < adj[start].size())
			start = v;
	// pseudo-peripheral vertex: the last vertex reached by a breadth-first search, twice
	std::vector<int> dist(vcount);
	std::vector<unsigned> queue;
	queue.reserve(vcount);
	for (int rep = 0; rep < 2; ++rep)
	{
		std::fill(dist.begin(), dist.end(), -1);
		queue.clear();
		queue.push_back(start);
		dist[start] = 0;
		for (size_t q = 0; q < queue.size(); ++q)
			for (unsigned w : adj[queue[q]])
				if (dist[w] < 0)
					dist[w] = dist[queue[q]] + 1, queue.push_back(w);
		start = queue.back();
	}

	std::vector<unsigned> order;
	order.reserve(vcount);
	std::vector<char> seen(vcount, 0);
	std::vector<unsigned> next;
	while (order.size() < vcount)
	{
		unsigned s = start;
		if (seen[s])
			for (s = 0; seen[s]; ++s)
				;
		size_t head = order.size();
		order.push_back(s);
		seen[s] = 1;
		for (; head < order.size(); ++head)
		{
			next.clear();
			for (unsigned w : adj[order[head]])
				if (!seen[w])
					seen[w] = 1, next.push_back(w);
			std::stable_sort(next.begin(), next.end(), [&](unsigned a, unsigned b) { return adj[a].size() < adj[b].size(); });
			order.insert(order.end(), next.begin(), next.end());
		}
	}
	return order;
}

struct EncodedCluster
{
	ClusterHeader header{};
	std::vector<uint32_t> words; // [uv1Min (2 words, meshes with uv1)] vertex stream, index stream
	uint32_t vertexOffset = 0;   // bytes inside `words`
	uint32_t indexOffset = 0;
	uint32_t triangleCount = 0;
	uint32_t vertexCount = 0;

	uint32_t dataBytes() const { return uint32_t(words.size() * 4); }
	uint32_t sizeInPage() const { return uint32_t(sizeof(ClusterHeader)) + dataBytes(); }
};

EncodedCluster encodeCluster(const WorkMesh& mesh, const Cluster& c, uint32_t normalBits)
{
	EncodedCluster e;
	ClusterHeader& h = e.header;

	std::vector<unsigned int> meshletVertices(c.indices.size());
	std::vector<unsigned char> localTriangles(c.indices.size());
	size_t vcount = meshopt_extractMeshletIndices(meshletVertices.data(), localTriangles.data(), c.indices.data(), c.indices.size());
	meshletVertices.resize(vcount);
	const size_t tcount = c.indices.size() / 3;
	if (vcount == 0 || vcount > 128 || tcount == 0 || tcount > 128)
		throw BuildError{"cluster exceeds encodable limits"};

	e.vertexCount = uint32_t(vcount);
	e.triangleCount = uint32_t(tcount);

	// vertex order: Cuthill-McKee; localVertices[i] = mesh vertex of cluster vertex i
	std::vector<unsigned> order = cuthillMcKee(vcount, localTriangles.data(), localTriangles.size());
	std::vector<unsigned> newId(vcount);
	std::vector<unsigned int> localVertices(vcount);
	for (size_t i = 0; i < vcount; ++i)
	{
		newId[order[i]] = unsigned(i);
		localVertices[i] = meshletVertices[order[i]];
	}

	// triangles: smallest index first (rotation keeps the winding), sorted by it
	struct Tri
	{
		unsigned m, a, b;
	};
	std::vector<Tri> tris(tcount);
	for (size_t t = 0; t < tcount; ++t)
	{
		unsigned x = newId[localTriangles[t * 3]], y = newId[localTriangles[t * 3 + 1]], z = newId[localTriangles[t * 3 + 2]];
		if (y < x && y < z)
			tris[t] = {y, z, x};
		else if (z < x && z < y)
			tris[t] = {z, x, y};
		else
			tris[t] = {x, y, z};
	}
	std::stable_sort(tris.begin(), tris.end(), [](const Tri& p, const Tri& q) { return p.m != q.m ? p.m < q.m : std::max(p.a, p.b) < std::max(q.a, q.b); });

	meshopt_Bounds b = meshopt_computeClusterBounds(c.indices.data(), c.indices.size(), mesh.positions.data(), mesh.vertexCount, sizeof(float) * 3);
	h.cullCenter[0] = b.center[0];
	h.cullCenter[1] = b.center[1];
	h.cullCenter[2] = b.center[2];
	h.cullRadius = b.radius;
	h.cone = uint32_t(uint8_t(b.cone_axis_s8[0])) | (uint32_t(uint8_t(b.cone_axis_s8[1])) << 8) | (uint32_t(uint8_t(b.cone_axis_s8[2])) << 16) |
	    (uint32_t(uint8_t(b.cone_cutoff_s8)) << 24);

	int32_t pmin[3] = {INT32_MAX, INT32_MAX, INT32_MAX}, pmax[3] = {INT32_MIN, INT32_MIN, INT32_MIN};
	int32_t u0min[2] = {INT32_MAX, INT32_MAX}, u0max[2] = {INT32_MIN, INT32_MIN};
	int32_t u1min[2] = {0, 0}, u1max[2] = {0, 0};
	if (mesh.hasUv1)
		u1min[0] = u1min[1] = INT32_MAX, u1max[0] = u1max[1] = INT32_MIN;

	for (unsigned int v : localVertices)
	{
		for (int k = 0; k < 3; ++k)
		{
			pmin[k] = std::min(pmin[k], mesh.qpos[v * 3 + k]);
			pmax[k] = std::max(pmax[k], mesh.qpos[v * 3 + k]);
		}
		for (int k = 0; k < 2; ++k)
		{
			u0min[k] = std::min(u0min[k], mesh.quv0[v * 2 + k]);
			u0max[k] = std::max(u0max[k], mesh.quv0[v * 2 + k]);
			if (mesh.hasUv1)
			{
				u1min[k] = std::min(u1min[k], mesh.quv1[v * 2 + k]);
				u1max[k] = std::max(u1max[k], mesh.quv1[v * 2 + k]);
			}
		}
	}

	for (int k = 0; k < 3; ++k)
		h.posMin[k] = pmin[k];

	uint32_t bx = bitsFor(uint32_t(int64_t(pmax[0]) - pmin[0]));
	uint32_t by = bitsFor(uint32_t(int64_t(pmax[1]) - pmin[1]));
	uint32_t bz = bitsFor(uint32_t(int64_t(pmax[2]) - pmin[2]));
	uint32_t u0x = bitsFor(uint32_t(int64_t(u0max[0]) - u0min[0]));
	uint32_t u0y = bitsFor(uint32_t(int64_t(u0max[1]) - u0min[1]));
	uint32_t u1x = mesh.hasUv1 ? bitsFor(uint32_t(int64_t(u1max[0]) - u1min[0])) : 0;
	uint32_t u1y = mesh.hasUv1 ? bitsFor(uint32_t(int64_t(u1max[1]) - u1min[1])) : 0;
	if (bx > 31 || by > 31 || bz > 31 || u0x > 31 || u0y > 31 || u1x > 31 || u1y > 31)
		throw BuildError{"cluster range exceeds 31 bits; lower position/uv precision"};

	// index stream: one 7-bit anchor per 32 triangles, then per triangle
	// (m - anchor) | (a - m - 1) << baseBits | (b - m - 1) << (baseBits + deltaBits)
	uint32_t anchors = 0, maxBase = 0, maxDelta = 0;
	for (size_t t = 0; t < tcount; ++t)
	{
		unsigned anchor = tris[t & ~size_t(31)].m;
		if ((t & 31) == 0)
			anchors |= anchor << (7 * (t >> 5));
		maxBase = std::max(maxBase, tris[t].m - anchor);
		maxDelta = std::max(maxDelta, std::max(tris[t].a, tris[t].b) - tris[t].m - 1);
	}
	uint32_t baseBits = bitsFor(maxBase), deltaBits = bitsFor(maxDelta);

	uint32_t stride = bx + by + bz + 2 * normalBits + (mesh.hasTangents ? kTangentAngleBits + 1 : 0u) + u0x + u0y + u1x + u1y + (mesh.hasColors ? 32u : 0u) +
		(mesh.hasExtraUv ? 192u : 0u);
	if (stride >= 512)
		throw BuildError{"vertex stride exceeds 511 bits"};

	h.counts = uint32_t(vcount - 1) | (uint32_t(tcount - 1) << 7) | (uint32_t(c.material) << 14);
	h.bits = bx | (by << 5) | (bz << 10) | (baseBits << 15) | (deltaBits << 18) | (stride << 21);
	h.uv0Min[0] = u0min[0];
	h.uv0Min[1] = u0min[1];
	h.uvBits = u0x | (u0y << 5) | (u1x << 10) | (u1y << 15);

	if (mesh.hasUv1)
	{
		e.words.push_back(uint32_t(u1min[0]));
		e.words.push_back(uint32_t(u1min[1]));
	}
	e.vertexOffset = uint32_t(e.words.size() * 4);

	BitWriter vw;
	for (unsigned int v : localVertices)
	{
		vw.write(uint32_t(mesh.qpos[v * 3 + 0] - pmin[0]), bx);
		vw.write(uint32_t(mesh.qpos[v * 3 + 1] - pmin[1]), by);
		vw.write(uint32_t(mesh.qpos[v * 3 + 2] - pmin[2]), bz);

		uint32_t ox, oy;
		octEncode(&mesh.normals[v * 3], normalBits, ox, oy);
		vw.write(ox, normalBits);
		vw.write(oy, normalBits);

		if (mesh.hasTangents)
		{
			vw.write(encodeTangentAngle(&mesh.tangents[v * 4], ox, oy, normalBits), kTangentAngleBits);
			vw.write(mesh.tangents[v * 4 + 3] < 0.f ? 1u : 0u, 1);
		}

		vw.write(uint32_t(mesh.quv0[v * 2 + 0] - u0min[0]), u0x);
		vw.write(uint32_t(mesh.quv0[v * 2 + 1] - u0min[1]), u0y);
		if (mesh.hasUv1)
		{
			vw.write(uint32_t(mesh.quv1[v * 2 + 0] - u1min[0]), u1x);
			vw.write(uint32_t(mesh.quv1[v * 2 + 1] - u1min[1]), u1y);
		}
		if (mesh.hasColors)
		{
			vw.write(mesh.colors[v] & 0xFFFF, 16);
			vw.write(mesh.colors[v] >> 16, 16);
		}
		if (mesh.hasExtraUv)
			for (int k = 0; k < 12; ++k)
				vw.write(mesh.extraUv[v * 12 + k], 16);
	}
	vw.words.resize(vw.byteSize() / 4);
	e.words.insert(e.words.end(), vw.words.begin(), vw.words.end());
	e.indexOffset = uint32_t(e.words.size() * 4);

	BitWriter iw;
	iw.write(anchors, 32);
	for (size_t t = 0; t < tcount; ++t)
	{
		unsigned anchor = tris[t & ~size_t(31)].m;
		iw.write(tris[t].m - anchor, baseBits);
		iw.write(tris[t].a - tris[t].m - 1, deltaBits);
		iw.write(tris[t].b - tris[t].m - 1, deltaBits);
	}
	iw.words.resize(iw.byteSize() / 4);
	e.words.insert(e.words.end(), iw.words.begin(), iw.words.end());
	return e;
}

template <typename T>
void appendPod(std::vector<uint8_t>& blob, const T* data, size_t count)
{
	size_t bytes = sizeof(T) * count;
	size_t at = blob.size();
	blob.resize(at + bytes);
	if (bytes)
		memcpy(&blob[at], data, bytes);
}

void alignBlob(std::vector<uint8_t>& blob, size_t alignment)
{
	blob.resize((blob.size() + alignment - 1) / alignment * alignment, 0);
}

void runBuild(UnvgBuilder* builder, const UnvgMeshInput& in, UnvgBuildSettings s)
{
	auto tTotal = Clock::now();
	UnvgBuildStats& stats = builder->stats;
	stats = UnvgBuildStats{};

	s.maxTriangles = std::min<uint32_t>(std::max<uint32_t>(s.maxTriangles, 8u), 128u);
	s.maxVertices = std::min<uint32_t>(std::max<uint32_t>(s.maxVertices, 8u), 128u);
	// partitions may exceed the target by 1/3; the GPU cluster pass handles <= 32 clusters per group
	s.groupSize = std::min<uint32_t>(std::max<uint32_t>(s.groupSize, 4u), 24u);
	s.normalBits = std::min<uint32_t>(std::max<uint32_t>(s.normalBits, 6u), 15u);
	s.simplifyRatio = std::min(std::max(s.simplifyRatio, 0.1f), 0.9f);
	s.simplifyThreshold = std::min(std::max(s.simplifyThreshold, s.simplifyRatio), 0.99f);
	if (s.pageSize < (16u << 10) || s.pageSize > (128u << 10))
		s.pageSize = 128u << 10; // cluster data offsets are stored in 15-bit words

	unsigned threads = s.threadCount ? s.threadCount : std::max(1u, std::thread::hardware_concurrency());
	stats.threadsUsed = threads;

	// 1. prepare
	auto t0 = Clock::now();
	WorkMesh mesh = prepareMesh(in, s, stats);
	stats.msPrepare = msSince(t0);
	builder->progress.store(0.1f);
	if (builder->cancel.load())
		throw Cancelled{};

	// 2. DAG
	t0 = Clock::now();
	Dag dag = buildDag(builder, s, mesh, threads);
	stats.msDag = msSince(t0);
	stats.stuckGroups = dag.stuckGroups;

	// 3. order groups: terminal groups first (the top group and groups whose simplification got
	//    stuck: nothing coarser represents them, so they must live in the always-resident root
	//    pages), then coarsest level first; spatial order inside a level. Every page dependency then
	//    points to an earlier page, so any page prefix is upward-closed. Renumber groups and
	//    clusters in that order so pages own contiguous group/cluster ranges.
	t0 = Clock::now();
	const size_t groupCount = dag.groups.size();
	std::vector<unsigned int> groupOrder; // new -> old
	groupOrder.reserve(groupCount);
	size_t terminalGroups = 0;
	for (int pass = 0; pass < 2; ++pass)
		for (int level = dag.levelCount - 1; level >= 0; --level)
		{
			std::vector<unsigned int> ids;
			std::vector<float> centers;
			for (size_t g = 0; g < groupCount; ++g)
				if (dag.groups[g].depth == level && dag.groups[g].terminal == (pass == 0))
				{
					ids.push_back(unsigned(g));
					centers.insert(centers.end(), dag.groups[g].simplified.center, dag.groups[g].simplified.center + 3);
				}
			std::vector<unsigned int> remap(ids.size());
			if (!ids.empty())
				meshopt_spatialSortRemap(remap.data(), centers.data(), ids.size(), sizeof(float) * 3);
			std::vector<unsigned int> sorted(ids.size());
			for (size_t i = 0; i < ids.size(); ++i)
				sorted[remap[i]] = ids[i];
			groupOrder.insert(groupOrder.end(), sorted.begin(), sorted.end());
			if (pass == 0)
				terminalGroups += ids.size();
		}

	std::vector<unsigned int> groupNewId(groupCount);
	for (size_t i = 0; i < groupCount; ++i)
		groupNewId[groupOrder[i]] = unsigned(i);

	// cluster order follows group order (clusters of a group are contiguous)
	std::vector<unsigned int> clusterOrder; // new -> old
	clusterOrder.reserve(dag.clusters.size());
	for (unsigned int og : groupOrder)
		for (int c : dag.groups[og].clusters)
			clusterOrder.push_back(unsigned(c));
	if (clusterOrder.size() != dag.clusters.size())
		throw BuildError{"internal error: cluster/group membership mismatch"};

	// 4. encode clusters (parallel)
	auto tEncode = Clock::now();
	std::vector<EncodedCluster> encoded(clusterOrder.size());
	parallelFor(clusterOrder.size(), threads, builder, [&](size_t i) {
		const Cluster& c = dag.clusters[clusterOrder[i]];
		encoded[i] = encodeCluster(mesh, c, s.normalBits);
		encoded[i].header.group = groupNewId[c.group];
		encoded[i].header.refinedGroup = c.refined < 0 ? kInvalid : groupNewId[c.refined];
		encoded[i].header.counts |= uint32_t(dag.groups[c.group].depth) << 22;
	});
	builder->progress.store(0.9f);

	// 5. pack groups into pages
	std::vector<Group> groups(groupCount);
	std::vector<Page> pages;
	{
		// the first root page is kept small (it is resident for every registered mesh); further
		// root pages (many terminal groups) and all streaming pages use the full page size
		const uint32_t budget = s.pageSize - uint32_t(sizeof(PageHeader));
		const uint32_t rootBudget = std::min(budget, kRootPageBytes - uint32_t(sizeof(PageHeader)));
		uint32_t used = budget + 1;
		uint32_t cluster = 0;
		for (size_t ng = 0; ng < groupCount; ++ng)
		{
			const GroupRec& rec = dag.groups[groupOrder[ng]];
			uint32_t size = 0;
			for (size_t k = 0; k < rec.clusters.size(); ++k)
				size += encoded[cluster + k].sizeInPage();
			if (size > budget)
				throw BuildError{"a cluster group does not fit into one page; increase page size"};

			uint32_t limit = pages.size() == 1 ? rootBudget : budget;
			if (used + size > limit && !(pages.size() == 1 && used == 0))
			{
				Page p{};
				p.firstGroup = uint32_t(ng);
				p.firstCluster = cluster;
				pages.push_back(p);
				used = 0;
			}

			Page& page = pages.back();
			Group& g = groups[ng];
			memcpy(g.center, rec.simplified.center, sizeof(g.center));
			g.radius = rec.simplified.radius;
			g.error = rec.simplified.error;
			g.depth = uint32_t(rec.depth);
			g.pageIndex = uint32_t(pages.size() - 1);
			g.firstCluster = cluster;
			g.clusterCount = uint32_t(rec.clusters.size());
			g.pageClusterOffset = cluster - page.firstCluster;
			g.flags = rec.terminal ? GROUP_FLAG_TERMINAL : 0;

			page.groupCount++;
			page.clusterCount += g.clusterCount;
			used += size;
			cluster += g.clusterCount;
		}
	}

	// root pages: every page up to the one holding the last terminal group
	uint32_t rootPageCount = 1;
	for (size_t ng = 0; ng < terminalGroups; ++ng)
		rootPageCount = std::max(rootPageCount, groups[ng].pageIndex + 1);

	// page dependencies: pages holding the groups that contain clusters simplified from this page's groups
	std::vector<std::vector<uint32_t>> pageDeps(pages.size());
	for (size_t i = 0; i < encoded.size(); ++i)
	{
		const ClusterHeader& h = encoded[i].header;
		if (h.refinedGroup == kInvalid)
			continue;
		uint32_t childPage = groups[h.refinedGroup].pageIndex;
		uint32_t parentPage = groups[h.group].pageIndex;
		if (childPage != parentPage)
			pageDeps[childPage].push_back(parentPage);
		if (parentPage > childPage)
			throw BuildError{"internal error: page dependency points to a later page"};
	}
	std::vector<uint32_t> depTable;
	for (size_t p = 0; p < pages.size(); ++p)
	{
		std::vector<uint32_t>& d = pageDeps[p];
		std::sort(d.begin(), d.end());
		d.erase(std::unique(d.begin(), d.end()), d.end());
		pages[p].depsOffset = uint32_t(depTable.size());
		pages[p].depsCount = uint32_t(d.size());
		depTable.insert(depTable.end(), d.begin(), d.end());
	}

	// hierarchy uses the final group numbering
	auto tHier = Clock::now();
	std::vector<Node> nodes = buildHierarchy(groups, size_t(dag.levelCount), 8);
	stats.msHierarchy = msSince(tHier);

	// levels
	std::vector<Level> levels(size_t(dag.levelCount));
	for (size_t i = 0; i < encoded.size(); ++i)
	{
		Level& l = levels[(encoded[i].header.counts >> 22) & 63];
		l.triangles += encoded[i].triangleCount;
		l.clusters++;
	}
	for (const Group& g : groups)
		levels[g.depth].groups++;

	// 6. serialise
	std::vector<uint8_t>& blob = builder->blob;
	blob.clear();
	MeshHeader header{};
	blob.resize(sizeof(MeshHeader));

	header.groupTableOffset = uint32_t(blob.size());
	appendPod(blob, groups.data(), groups.size());
	alignBlob(blob, 16);
	header.nodeTableOffset = uint32_t(blob.size());
	appendPod(blob, nodes.data(), nodes.size());
	alignBlob(blob, 16);
	header.pageTableOffset = uint32_t(blob.size());
	size_t pageTableAt = blob.size();
	appendPod(blob, pages.data(), pages.size()); // patched below with data offsets
	alignBlob(blob, 16);
	header.pageDepsOffset = uint32_t(blob.size());
	appendPod(blob, depTable.data(), depTable.size());
	alignBlob(blob, 16);
	header.levelTableOffset = uint32_t(blob.size());
	appendPod(blob, levels.data(), levels.size());
	alignBlob(blob, 256);
	header.pageDataOffset = uint32_t(blob.size());

	uint64_t geometryBytes = 0;
	uint32_t totalTriangles = 0, totalVertices = 0;
	header.streamDataOffset = 0;
	for (size_t p = 0; p < pages.size(); ++p)
	{
		Page& page = pages[p];
		alignBlob(blob, 16);
		size_t pageStart = blob.size();
		page.dataOffset = uint32_t(pageStart - header.pageDataOffset);
		if (p == rootPageCount)
			header.streamDataOffset = uint32_t(pageStart);

		PageHeader ph{};
		ph.clusterCount = page.clusterCount;
		ph.clusterHeaderOffset = sizeof(PageHeader);
		ph.geometryOffset = uint32_t(sizeof(PageHeader) + sizeof(ClusterHeader) * page.clusterCount);

		uint32_t cursor = ph.geometryOffset;
		for (uint32_t k = 0; k < page.clusterCount; ++k)
		{
			EncodedCluster& e = encoded[page.firstCluster + k];
			uint32_t vertexWord = (cursor + e.vertexOffset) / 4, indexWord = (cursor + e.indexOffset) / 4;
			if (indexWord >= (1u << 15))
				throw BuildError{"internal error: cluster data offset exceeds 15 bits"};
			e.header.offsets = vertexWord | (indexWord << 15);
			cursor += e.dataBytes();
			geometryBytes += e.dataBytes();
			totalTriangles += e.triangleCount;
			totalVertices += e.vertexCount;
		}
		ph.dataSize = cursor;
		page.dataSize = cursor;

		appendPod(blob, &ph, 1);
		for (uint32_t k = 0; k < page.clusterCount; ++k)
			appendPod(blob, &encoded[page.firstCluster + k].header, 1);
		for (uint32_t k = 0; k < page.clusterCount; ++k)
		{
			const EncodedCluster& e = encoded[page.firstCluster + k];
			appendPod(blob, e.words.data(), e.words.size());
		}
		if (blob.size() - pageStart != cursor)
			throw BuildError{"internal error: page size mismatch"};
	}
	memcpy(&blob[pageTableAt], pages.data(), sizeof(Page) * pages.size());
	if (header.streamDataOffset == 0)
		header.streamDataOffset = uint32_t(blob.size()); // every page is a root page

	header.magic = UNVG_MAGIC;
	header.version = UNVG_FORMAT_VERSION;
	header.headerSize = sizeof(MeshHeader);
	header.meshFlags = (mesh.hasTangents ? UNVG_MESH_HAS_TANGENTS : 0) | (mesh.hasUv1 ? UNVG_MESH_HAS_UV1 : 0) | (mesh.hasColors ? UNVG_MESH_HAS_COLORS : 0) |
		(mesh.hasExtraUv ? UNVG_MESH_HAS_EXTRA_UV : 0) |
	    (mesh.separateXZ ? UNVG_MESH_XZ_PRECISION : 0);
	header.positionPrecisionXZ = mesh.positionPrecisionXZ;
	header.clusterCount = uint32_t(encoded.size());
	header.groupCount = uint32_t(groups.size());
	header.nodeCount = uint32_t(nodes.size());
	header.pageCount = uint32_t(pages.size());
	header.levelCount = uint32_t(dag.levelCount);
	header.materialCount = mesh.materialCount;
	header.rootPageCount = rootPageCount;
	header.tangentAngleBits = kTangentAngleBits;
	header.pageSize = s.pageSize;
	header.positionPrecision = mesh.positionPrecision;
	header.uvPrecision = mesh.uvPrecision;
	header.normalBits = s.normalBits;
	header.maxClusterTriangles = s.maxTriangles;
	memcpy(header.aabbMin, mesh.aabbMin, sizeof(header.aabbMin));
	memcpy(header.aabbMax, mesh.aabbMax, sizeof(header.aabbMax));
	header.lodRootError = groups.empty() ? 0.f : groups[0].error;
	{
		float dx = mesh.aabbMax[0] - mesh.aabbMin[0], dy = mesh.aabbMax[1] - mesh.aabbMin[1], dz = mesh.aabbMax[2] - mesh.aabbMin[2];
		header.boundsRadius = 0.5f * std::sqrt(dx * dx + dy * dy + dz * dz);
	}
	header.sourceTriangles = stats.sourceTriangles;
	header.sourceVertices = stats.sourceVertices;
	header.totalTriangles = totalTriangles;
	header.totalVertices = totalVertices;
	header.pageDepsCount = uint32_t(depTable.size());
	header.rootNodeCount = uint32_t(dag.levelCount);
	header.blobSize = uint32_t(blob.size());
	if (blob.size() > 0xFFFFFFFFull)
		throw BuildError{"blob exceeds 4 GB"};
	memcpy(blob.data(), &header, sizeof(header));

	stats.msEncode = msSince(tEncode);
	stats.totalTriangles = totalTriangles;
	stats.totalVertices = totalVertices;
	stats.clusterCount = header.clusterCount;
	stats.groupCount = header.groupCount;
	stats.nodeCount = header.nodeCount;
	stats.pageCount = header.pageCount;
	stats.levelCount = header.levelCount;
	stats.blobBytes = blob.size();
	stats.geometryBytes = geometryBytes;
	stats.msTotal = msSince(tTotal);
	builder->progress.store(1.f);
}

} // namespace

// ---------------------------------------------------------------------------------------------
// C API
// ---------------------------------------------------------------------------------------------

UNVG_API uint32_t unvgGetFormatVersion(void)
{
	return UNVG_FORMAT_VERSION;
}

UNVG_API void unvgDefaultSettings(UnvgBuildSettings* s)
{
	if (!s)
		return;
	*s = UnvgBuildSettings{};
	s->maxTriangles = 128;
	s->maxVertices = 128;
	s->groupSize = 16;
	s->threadCount = 0;
	s->simplifyRatio = 0.5f;
	s->simplifyThreshold = 0.85f;
	s->normalWeight = 0.5f;
	s->uvWeight = 0.25f;
	s->colorWeight = 0.25f;
	s->positionPrecision = INT32_MIN;
	s->positionPrecisionXZ = INT32_MIN;
	s->normalBits = 10;
	s->uvPrecision = 13;
	s->pageSize = 128u << 10;
	s->flags = UNVG_BUILD_PERMISSIVE | UNVG_BUILD_SLOPPY_FALLBACK | UNVG_BUILD_KEEP_TANGENTS | UNVG_BUILD_KEEP_UV1 | UNVG_BUILD_KEEP_COLORS;
}

UNVG_API UnvgBuilder* unvgCreate(void)
{
	return new (std::nothrow) UnvgBuilder();
}

UNVG_API void unvgDestroy(UnvgBuilder* builder)
{
	delete builder;
}

UNVG_API int32_t unvgBuild(UnvgBuilder* builder, const UnvgMeshInput* mesh, const UnvgBuildSettings* settings)
{
	if (!builder)
		return UNVG_STATUS_FAILED;

	builder->status.store(UNVG_STATUS_RUNNING);
	builder->progress.store(0.f);
	builder->error.clear();
	builder->blob.clear();

	if (!mesh || !settings)
	{
		builder->error = "null mesh or settings";
		builder->status.store(UNVG_STATUS_FAILED);
		return UNVG_STATUS_FAILED;
	}

	try
	{
		runBuild(builder, *mesh, *settings);
		builder->status.store(UNVG_STATUS_DONE);
	}
	catch (const BuildError& e)
	{
		builder->error = e.message;
		builder->blob.clear();
		builder->status.store(UNVG_STATUS_FAILED);
	}
	catch (const Cancelled&)
	{
		builder->error = "cancelled";
		builder->blob.clear();
		builder->status.store(UNVG_STATUS_CANCELLED);
	}
	catch (const std::bad_alloc&)
	{
		builder->error = "out of memory";
		builder->blob.clear();
		builder->status.store(UNVG_STATUS_FAILED);
	}
	catch (const std::exception& e)
	{
		builder->error = e.what();
		builder->blob.clear();
		builder->status.store(UNVG_STATUS_FAILED);
	}
	catch (...)
	{
		builder->error = "unknown error";
		builder->blob.clear();
		builder->status.store(UNVG_STATUS_FAILED);
	}

	return builder->status.load();
}

UNVG_API float unvgGetProgress(const UnvgBuilder* builder)
{
	return builder ? builder->progress.load() : 0.f;
}

UNVG_API void unvgCancel(UnvgBuilder* builder)
{
	if (builder)
		builder->cancel.store(true);
}

UNVG_API int32_t unvgGetStatus(const UnvgBuilder* builder)
{
	return builder ? builder->status.load() : UNVG_STATUS_FAILED;
}

UNVG_API const char* unvgGetError(const UnvgBuilder* builder)
{
	return builder ? builder->error.c_str() : "null builder";
}

UNVG_API void unvgGetStats(const UnvgBuilder* builder, UnvgBuildStats* stats)
{
	if (builder && stats)
		*stats = builder->stats;
}

UNVG_API uint64_t unvgGetBlobSize(const UnvgBuilder* builder)
{
	return builder ? builder->blob.size() : 0;
}

UNVG_API int32_t unvgCopyBlob(const UnvgBuilder* builder, void* destination, uint64_t destinationSize)
{
	if (!builder || !destination || destinationSize < builder->blob.size())
		return 0;
	memcpy(destination, builder->blob.data(), builder->blob.size());
	return 1;
}
