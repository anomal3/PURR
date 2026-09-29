// vgeo_cli: offline test harness for the builder.
//   vgeo_cli rock <subdivisions> [--threads N] [--runs N]   procedural closed rock (icosphere + fbm)
//   vgeo_cli obj <path.obj> [--threads N]
// Builds the DAG, decodes every cluster from the blob, validates DAG invariants and checks that
// LOD cuts for a sweep of views are watertight (no cracks) whenever the source is.
#define FAST_OBJ_IMPLEMENTATION
#include "fast_obj.h"

#include "vgeo_builder.h"
#include "vg_format.h"

#include <algorithm>
#include <cfloat>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <map>
#include <string>
#include <unordered_map>
#include <vector>

using namespace unvg;

struct Mesh
{
	std::vector<float> positions, normals, uv0;
	std::vector<uint32_t> indices, materials;
	uint32_t materialCount = 1;
};

// ---------------------------------------------------------------------------------------------
// procedural rock

static float hash3(int x, int y, int z)
{
	uint32_t h = uint32_t(x) * 73856093u ^ uint32_t(y) * 19349663u ^ uint32_t(z) * 83492791u;
	h = (h ^ (h >> 13)) * 1274126177u;
	return float(h & 0xFFFFFF) / float(0xFFFFFF) * 2.f - 1.f;
}

static float valueNoise(float x, float y, float z)
{
	int ix = int(std::floor(x)), iy = int(std::floor(y)), iz = int(std::floor(z));
	float fx = x - ix, fy = y - iy, fz = z - iz;
	auto s = [](float t) { return t * t * (3 - 2 * t); };
	float ux = s(fx), uy = s(fy), uz = s(fz);
	float r = 0;
	for (int k = 0; k < 8; ++k)
	{
		int dx = k & 1, dy = (k >> 1) & 1, dz = (k >> 2) & 1;
		float w = (dx ? ux : 1 - ux) * (dy ? uy : 1 - uy) * (dz ? uz : 1 - uz);
		r += w * hash3(ix + dx, iy + dy, iz + dz);
	}
	return r;
}

static float fbm(float x, float y, float z)
{
	float a = 0.5f, f = 1.f, r = 0.f;
	for (int o = 0; o < 7; ++o)
	{
		r += a * valueNoise(x * f, y * f, z * f);
		a *= 0.5f, f *= 2.03f;
	}
	return r;
}

static Mesh makeRock(int subdivisions)
{
	const float t = (1.f + std::sqrt(5.f)) / 2.f;
	std::vector<float> v = {-1, t, 0, 1, t, 0, -1, -t, 0, 1, -t, 0, 0, -1, t, 0, 1, t, 0, -1, -t, 0, 1, -t, t, 0, -1, t, 0, 1, -t, 0, -1, -t, 0, 1};
	std::vector<uint32_t> f = {0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
	    3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1};

	for (int s = 0; s < subdivisions; ++s)
	{
		std::unordered_map<uint64_t, uint32_t> mid;
		auto midpoint = [&](uint32_t a, uint32_t b) {
			uint64_t key = a < b ? (uint64_t(a) << 32 | b) : (uint64_t(b) << 32 | a);
			auto it = mid.find(key);
			if (it != mid.end())
				return it->second;
			uint32_t id = uint32_t(v.size() / 3);
			for (int k = 0; k < 3; ++k)
				v.push_back((v[a * 3 + k] + v[b * 3 + k]) * 0.5f);
			mid.emplace(key, id);
			return id;
		};
		std::vector<uint32_t> nf;
		nf.reserve(f.size() * 4);
		for (size_t i = 0; i < f.size(); i += 3)
		{
			uint32_t a = f[i], b = f[i + 1], c = f[i + 2];
			uint32_t ab = midpoint(a, b), bc = midpoint(b, c), ca = midpoint(c, a);
			uint32_t tri[12] = {a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca};
			nf.insert(nf.end(), tri, tri + 12);
		}
		f.swap(nf);
	}

	size_t vc = v.size() / 3;
	std::vector<float> pos(vc * 3);
	for (size_t i = 0; i < vc; ++i)
	{
		float x = v[i * 3], y = v[i * 3 + 1], z = v[i * 3 + 2];
		float l = std::sqrt(x * x + y * y + z * z);
		x /= l, y /= l, z /= l;
		float r = 1.f + 0.35f * fbm(x * 1.7f + 3.1f, y * 1.7f, z * 1.7f - 1.3f);
		pos[i * 3] = x * r, pos[i * 3 + 1] = y * r * 0.8f, pos[i * 3 + 2] = z * r;
	}

	// smooth normals
	std::vector<float> nrm(vc * 3, 0.f);
	for (size_t i = 0; i < f.size(); i += 3)
	{
		const float* a = &pos[f[i] * 3];
		const float* b = &pos[f[i + 1] * 3];
		const float* c = &pos[f[i + 2] * 3];
		float e1[3] = {b[0] - a[0], b[1] - a[1], b[2] - a[2]}, e2[3] = {c[0] - a[0], c[1] - a[1], c[2] - a[2]};
		float n[3] = {e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0]};
		for (int k = 0; k < 3; ++k)
			for (int j = 0; j < 3; ++j)
				nrm[f[i + k] * 3 + j] += n[j];
	}

	// spherical UVs with a real seam: duplicate vertices of triangles crossing u=0/1
	Mesh m;
	m.materialCount = 2;
	std::vector<float> baseUv(vc * 2);
	for (size_t i = 0; i < vc; ++i)
	{
		float x = v[i * 3], y = v[i * 3 + 1], z = v[i * 3 + 2];
		float l = std::sqrt(x * x + y * y + z * z);
		baseUv[i * 2] = 0.5f + std::atan2(z, x) / (2.f * 3.14159265f);
		baseUv[i * 2 + 1] = 0.5f + std::asin(y / l) / 3.14159265f;
	}
	std::unordered_map<uint32_t, uint32_t> wrapped;
	auto emit = [&](uint32_t src, float u) {
		m.positions.insert(m.positions.end(), &pos[src * 3], &pos[src * 3] + 3);
		m.normals.insert(m.normals.end(), &nrm[src * 3], &nrm[src * 3] + 3);
		m.uv0.push_back(u);
		m.uv0.push_back(baseUv[src * 2 + 1]);
		return uint32_t(m.positions.size() / 3 - 1);
	};
	for (size_t i = 0; i < vc; ++i)
		emit(uint32_t(i), baseUv[i * 2]);
	for (size_t i = 0; i < f.size(); i += 3)
	{
		float u[3] = {baseUv[f[i] * 2], baseUv[f[i + 1] * 2], baseUv[f[i + 2] * 2]};
		float umax = std::max(u[0], std::max(u[1], u[2])), umin = std::min(u[0], std::min(u[1], u[2]));
		uint32_t tri[3] = {f[i], f[i + 1], f[i + 2]};
		if (umax - umin > 0.5f)
			for (int k = 0; k < 3; ++k)
				if (u[k] < 0.5f)
				{
					auto it = wrapped.find(tri[k]);
					if (it == wrapped.end())
						it = wrapped.emplace(tri[k], emit(tri[k], u[k] + 1.f)).first;
					tri[k] = it->second;
				}
		m.indices.insert(m.indices.end(), tri, tri + 3);
		float cy = pos[f[i] * 3 + 1] + pos[f[i + 1] * 3 + 1] + pos[f[i + 2] * 3 + 1];
		m.materials.push_back(cy > 0.f ? 1u : 0u); // two material slots split at the equator
	}
	return m;
}

static bool loadObj(const char* path, Mesh& m)
{
	fastObjMesh* obj = fast_obj_read(path);
	if (!obj)
		return false;
	std::map<std::tuple<unsigned, unsigned, unsigned>, uint32_t> map;
	size_t idx = 0;
	for (unsigned fi = 0; fi < obj->face_count; ++fi)
	{
		unsigned fv = obj->face_vertices[fi];
		std::vector<uint32_t> poly;
		for (unsigned k = 0; k < fv; ++k)
		{
			fastObjIndex ix = obj->indices[idx + k];
			auto key = std::make_tuple(ix.p, ix.t, ix.n);
			auto it = map.find(key);
			if (it == map.end())
			{
				uint32_t id = uint32_t(m.positions.size() / 3);
				m.positions.insert(m.positions.end(), &obj->positions[ix.p * 3], &obj->positions[ix.p * 3] + 3);
				if (ix.n)
					m.normals.insert(m.normals.end(), &obj->normals[ix.n * 3], &obj->normals[ix.n * 3] + 3);
				else
					m.normals.insert(m.normals.end(), {0.f, 0.f, 0.f});
				m.uv0.push_back(ix.t ? obj->texcoords[ix.t * 2] : 0.f);
				m.uv0.push_back(ix.t ? obj->texcoords[ix.t * 2 + 1] : 0.f);
				it = map.emplace(key, id).first;
			}
			poly.push_back(it->second);
		}
		for (unsigned k = 2; k < fv; ++k)
		{
			m.indices.push_back(poly[0]), m.indices.push_back(poly[k - 1]), m.indices.push_back(poly[k]);
			m.materials.push_back(0);
		}
		idx += fv;
	}
	fast_obj_destroy(obj);

	// fill missing normals with area-weighted face normals
	std::vector<float> acc(m.positions.size(), 0.f);
	for (size_t i = 0; i < m.indices.size(); i += 3)
	{
		const float* a = &m.positions[m.indices[i] * 3];
		const float* b = &m.positions[m.indices[i + 1] * 3];
		const float* c = &m.positions[m.indices[i + 2] * 3];
		float e1[3] = {b[0] - a[0], b[1] - a[1], b[2] - a[2]}, e2[3] = {c[0] - a[0], c[1] - a[1], c[2] - a[2]};
		float n[3] = {e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0]};
		for (int k = 0; k < 3; ++k)
			for (int j = 0; j < 3; ++j)
				acc[m.indices[i + k] * 3 + j] += n[j];
	}
	for (size_t v = 0; v < m.normals.size() / 3; ++v)
		if (m.normals[v * 3] == 0.f && m.normals[v * 3 + 1] == 0.f && m.normals[v * 3 + 2] == 0.f)
			for (int j = 0; j < 3; ++j)
				m.normals[v * 3 + j] = acc[v * 3 + j];
	return true;
}

// ---------------------------------------------------------------------------------------------
// blob decoding (reference decoder; the C# and HLSL decoders must match this)

struct DecodedCluster
{
	std::vector<int32_t> qpos; // int3 per vertex
	std::vector<uint32_t> tris;
	const ClusterHeader* h;
};

static uint32_t readBits(const uint8_t* base, uint64_t bitOffset, uint32_t bits)
{
	if (bits == 0)
		return 0;
	uint64_t word = bitOffset >> 5;
	uint32_t shift = uint32_t(bitOffset & 31);
	uint32_t lo, hi;
	memcpy(&lo, base + word * 4, 4);
	memcpy(&hi, base + word * 4 + 4, 4); // may read past the stream end inside the page: masked out
	uint64_t v = (uint64_t(hi) << 32 | lo) >> shift;
	return uint32_t(v & ((uint64_t(1) << bits) - 1));
}

struct Blob
{
	std::vector<uint8_t> data;
	const MeshHeader* header;
	const Group* groups;
	const Node* nodes;
	const Page* pages;
	std::vector<DecodedCluster> clusters;
};

static bool decodeBlob(Blob& b)
{
	b.data.resize(b.data.size() + 8, 0); // padding for readBits (before taking any pointers)
	b.header = reinterpret_cast<const MeshHeader*>(b.data.data());
	const MeshHeader& H = *b.header;
	if (H.magic != UNVG_MAGIC || H.version != UNVG_FORMAT_VERSION)
		return false;
	b.groups = reinterpret_cast<const Group*>(&b.data[H.groupTableOffset]);
	b.nodes = reinterpret_cast<const Node*>(&b.data[H.nodeTableOffset]);
	b.pages = reinterpret_cast<const Page*>(&b.data[H.pageTableOffset]);

	b.clusters.resize(H.clusterCount);
	for (uint32_t p = 0; p < H.pageCount; ++p)
	{
		const Page& page = b.pages[p];
		const uint8_t* pd = &b.data[H.pageDataOffset + page.dataOffset];
		const PageHeader* ph = reinterpret_cast<const PageHeader*>(pd);
		if (ph->clusterCount != page.clusterCount)
			return false;
		const ClusterHeader* ch = reinterpret_cast<const ClusterHeader*>(pd + ph->clusterHeaderOffset);
		for (uint32_t k = 0; k < page.clusterCount; ++k)
		{
			const ClusterHeader& h = ch[k];
			DecodedCluster& dc = b.clusters[page.firstCluster + k];
			dc.h = &h;
			uint32_t vcount = (h.counts & 127) + 1, tcount = ((h.counts >> 7) & 127) + 1;
			uint32_t bx = h.bits & 31, by = (h.bits >> 5) & 31, bz = (h.bits >> 10) & 31;
			uint32_t baseBits = (h.bits >> 15) & 7, deltaBits = (h.bits >> 18) & 7, stride = (h.bits >> 21) & 511;
			const uint8_t* vb = pd + (h.offsets & 0x7FFF) * 4;
			const uint8_t* ib = pd + ((h.offsets >> 15) & 0x7FFF) * 4;
			dc.qpos.resize(vcount * 3);
			for (uint32_t v = 0; v < vcount; ++v)
			{
				uint64_t o = uint64_t(v) * stride;
				dc.qpos[v * 3 + 0] = h.posMin[0] + int32_t(readBits(vb, o, bx));
				dc.qpos[v * 3 + 1] = h.posMin[1] + int32_t(readBits(vb, o + bx, by));
				dc.qpos[v * 3 + 2] = h.posMin[2] + int32_t(readBits(vb, o + bx + by, bz));
			}
			// anchor per 32 triangles, then (m - anchor, a - m - 1, b - m - 1) per triangle
			uint32_t anchors;
			memcpy(&anchors, ib, 4);
			uint32_t recBits = baseBits + 2 * deltaBits;
			dc.tris.resize(tcount * 3);
			for (uint32_t t = 0; t < tcount; ++t)
			{
				uint32_t rec = readBits(ib + 4, uint64_t(t) * recBits, recBits);
				uint32_t m = ((anchors >> (7 * (t >> 5))) & 127) + (rec & ((1u << baseBits) - 1));
				dc.tris[t * 3 + 0] = m;
				dc.tris[t * 3 + 1] = m + 1 + ((rec >> baseBits) & ((1u << deltaBits) - 1));
				dc.tris[t * 3 + 2] = m + 1 + ((rec >> (baseBits + deltaBits)) & ((1u << deltaBits) - 1));
				for (int k = 0; k < 3; ++k)
					if (dc.tris[t * 3 + k] >= vcount)
						return false;
			}
		}
	}
	return true;
}

// ---------------------------------------------------------------------------------------------
// LOD cut (reference implementation of the runtime rule)

static float projectedError(const float* center, float radius, float error, const float* eye, float proj, float znear)
{
	if (error == FLT_MAX)
		return FLT_MAX;
	float dx = center[0] - eye[0], dy = center[1] - eye[1], dz = center[2] - eye[2];
	float d = std::max(std::sqrt(dx * dx + dy * dy + dz * dz) - radius, znear);
	return error / d * proj * 0.5f; // fraction of screen height
}

struct CutResult
{
	size_t triangles = 0;
	size_t clusters = 0;
	size_t openEdges = 0;
	size_t nonManifoldEdges = 0;
};

static CutResult evaluateCut(const Blob& b, const float* eye, float thresholdPixels, float screenHeight, bool checkEdges)
{
	const float proj = 1.f / std::tan(30.f * 3.14159265f / 180.f); // 60 deg vertical fov
	const float znear = 0.01f;
	const float threshold = thresholdPixels / screenHeight;
	auto coarsen = [&](uint32_t g) {
		const Group& G = b.groups[g];
		return projectedError(G.center, G.radius, G.error, eye, proj, znear) <= threshold;
	};

	CutResult r;
	std::unordered_map<uint64_t, int> edges; // undirected edge between quantised positions -> use count
	std::unordered_map<uint64_t, uint32_t> vertexIds;
	auto vid = [&](const int32_t* q) {
		uint64_t h = uint64_t(uint32_t(q[0])) * 0x9E3779B97F4A7C15ull ^ uint64_t(uint32_t(q[1])) * 0xC2B2AE3D27D4EB4Full ^ uint64_t(uint32_t(q[2])) * 0x165667B19E3779F9ull;
		auto it = vertexIds.find(h);
		if (it == vertexIds.end())
			it = vertexIds.emplace(h, uint32_t(vertexIds.size())).first;
		return it->second;
	};

	for (const DecodedCluster& c : b.clusters)
	{
		const ClusterHeader& h = *c.h;
		bool render = !coarsen(h.group) && (h.refinedGroup == kInvalid || coarsen(h.refinedGroup));
		if (!render)
			continue;
		r.clusters++;
		r.triangles += c.tris.size() / 3;
		if (!checkEdges)
			continue;
		for (size_t i = 0; i < c.tris.size(); i += 3)
		{
			uint32_t v[3] = {vid(&c.qpos[c.tris[i] * 3]), vid(&c.qpos[c.tris[i + 1] * 3]), vid(&c.qpos[c.tris[i + 2] * 3])};
			for (int e = 0; e < 3; ++e)
			{
				uint32_t a = v[e], bb = v[(e + 1) % 3];
				if (a == bb)
					continue;
				uint64_t key = a < bb ? (uint64_t(a) << 32 | bb) : (uint64_t(bb) << 32 | a);
				edges[key]++;
			}
		}
	}
	for (auto& kv : edges)
	{
		if (kv.second == 1)
			r.openEdges++;
		else if (kv.second > 2)
			r.nonManifoldEdges++;
	}
	return r;
}

// ---------------------------------------------------------------------------------------------

int main(int argc, char** argv)
{
	if (argc < 3)
	{
		printf("usage: vgeo_cli rock <subdivisions> | obj <path> [--threads N] [--runs N] [--no-cut]\n");
		return 2;
	}

	unsigned threads = 0;
	int runs = 1;
	bool cut = true;
	for (int i = 3; i < argc; ++i)
	{
		if (!strcmp(argv[i], "--threads") && i + 1 < argc)
			threads = unsigned(atoi(argv[++i]));
		else if (!strcmp(argv[i], "--runs") && i + 1 < argc)
			runs = atoi(argv[++i]);
		else if (!strcmp(argv[i], "--no-cut"))
			cut = false;
	}

	Mesh mesh;
	auto tLoad = std::chrono::high_resolution_clock::now();
	if (!strcmp(argv[1], "rock"))
		mesh = makeRock(atoi(argv[2]));
	else if (!strcmp(argv[1], "obj"))
	{
		if (!loadObj(argv[2], mesh))
		{
			printf("failed to load %s\n", argv[2]);
			return 1;
		}
	}
	else
		return 2;
	double loadMs = std::chrono::duration<double, std::milli>(std::chrono::high_resolution_clock::now() - tLoad).count();
	printf("input: %zu triangles, %zu vertices (generated/loaded in %.0f ms)\n", mesh.indices.size() / 3, mesh.positions.size() / 3, loadMs);

	UnvgMeshInput in{};
	in.vertexCount = uint32_t(mesh.positions.size() / 3);
	in.indexCount = uint32_t(mesh.indices.size());
	in.positions = mesh.positions.data();
	in.normals = mesh.normals.data();
	in.uv0 = mesh.uv0.data();
	in.indices = mesh.indices.data();
	in.triangleMaterial = mesh.materials.data();
	in.materialCount = mesh.materialCount;

	UnvgBuildSettings settings;
	unvgDefaultSettings(&settings);
	settings.threadCount = threads;

	std::vector<uint8_t> firstBlob;
	Blob blob;
	UnvgBuildStats st{};
	for (int run = 0; run < runs; ++run)
	{
		UnvgBuilder* builder = unvgCreate();
		int status = unvgBuild(builder, &in, &settings);
		if (status != UNVG_STATUS_DONE)
		{
			printf("build failed: %s\n", unvgGetError(builder));
			return 1;
		}
		unvgGetStats(builder, &st);
		std::vector<uint8_t> data(size_t(unvgGetBlobSize(builder)));
		unvgCopyBlob(builder, data.data(), data.size());
		unvgDestroy(builder);

		printf("run %d: total %.0f ms (prepare %.0f, dag %.0f, hierarchy %.1f, encode %.0f) threads=%u\n", run, st.msTotal, st.msPrepare, st.msDag, st.msHierarchy,
		    st.msEncode, st.threadsUsed);
		if (run == 0)
			firstBlob = data;
		else if (data != firstBlob)
		{
			printf("DETERMINISM FAILURE: run %d produced a different blob\n", run);
			return 1;
		}
		blob.data = std::move(data);
	}
	if (runs > 1)
		printf("determinism: %d runs bit-identical\n", runs);

	printf("clusters %u, groups %u, nodes %u, pages %u, levels %u, stuck groups %u\n", st.clusterCount, st.groupCount, st.nodeCount, st.pageCount, st.levelCount,
	    st.stuckGroups);
	printf("triangles: source %u, all levels %u (%.2fx), encoded vertices %u (%.2f per triangle)\n", st.sourceTriangles, st.totalTriangles,
	    double(st.totalTriangles) / st.sourceTriangles, st.totalVertices, double(st.totalVertices) / st.totalTriangles);
	printf("size: blob %.2f MB, geometry %.2f MB; %.2f bytes per source triangle, %.2f bytes per stored triangle\n", st.blobBytes / 1048576.0,
	    st.geometryBytes / 1048576.0, double(st.blobBytes) / st.sourceTriangles, double(st.blobBytes) / st.totalTriangles);
	{
		const MeshHeader* mh = reinterpret_cast<const MeshHeader*>(blob.data.data());
		printf("root pages %u of %u: resident prefix %.2f MB, streamable %.2f MB\n", mh->rootPageCount, mh->pageCount, mh->streamDataOffset / 1048576.0,
		    (mh->blobSize - mh->streamDataOffset) / 1048576.0);
	}

	if (!decodeBlob(blob))
	{
		printf("DECODE FAILURE\n");
		return 1;
	}

	const MeshHeader& H = *blob.header;
	const Level* levels = reinterpret_cast<const Level*>(&blob.data[H.levelTableOffset]);
	for (uint32_t l = 0; l < H.levelCount; ++l)
		printf("  level %2u: %9u triangles, %7u clusters, %6u groups\n", l, levels[l].triangles, levels[l].clusters, levels[l].groups);

	// DAG invariants
	size_t violations = 0;
	for (const DecodedCluster& c : blob.clusters)
	{
		const ClusterHeader& h = *c.h;
		if (h.refinedGroup == kInvalid)
			continue;
		const Group& child = blob.groups[h.refinedGroup];
		const Group& parent = blob.groups[h.group];
		float dx = parent.center[0] - child.center[0], dy = parent.center[1] - child.center[1], dz = parent.center[2] - child.center[2];
		float d = std::sqrt(dx * dx + dy * dy + dz * dz);
		bool containsChild = d + child.radius <= parent.radius * 1.0001f + 1e-5f;
		if (!(child.error <= parent.error) || !containsChild)
			violations++;
	}
	printf("monotonicity violations: %zu\n", violations);

	if (!cut)
		return violations ? 1 : 0;

	// crack sweep: a closed source must stay closed at every cut
	float cx = 0.5f * (H.aabbMin[0] + H.aabbMax[0]), cy = 0.5f * (H.aabbMin[1] + H.aabbMax[1]), cz = 0.5f * (H.aabbMin[2] + H.aabbMax[2]);
	float eye0[3] = {cx, cy, cz - 1e6f};
	CutResult lod0 = evaluateCut(blob, eye0, 0.f, 1080.f, true); // threshold 0: everything at source detail
	printf("source cut: %zu triangles, open edges %zu, non-manifold edges %zu\n", lod0.triangles, lod0.openEdges, lod0.nonManifoldEdges);

	bool cracks = false;
	const float distances[] = {0.5f, 1.5f, 3.f, 6.f, 12.f, 25.f, 50.f, 100.f, 400.f};
	for (float dist : distances)
	{
		float r = H.boundsRadius;
		float eye[3] = {cx + r * dist * 0.3f, cy + r * dist * 0.2f, cz - r * dist};
		CutResult c = evaluateCut(blob, eye, 1.f, 1080.f, true);
		bool ok = c.openEdges <= lod0.openEdges;
		cracks = cracks || !ok;
		printf("  view at %6.1f radii, 1px @1080p: %8zu triangles, %6zu clusters, open edges %zu%s\n", dist, c.triangles, c.clusters, c.openEdges, ok ? "" : "  <-- CRACK");
	}
	printf(cracks ? "RESULT: CRACKS DETECTED\n" : "RESULT: OK (watertight at every cut)\n");
	return (cracks || violations) ? 1 : 0;
}
