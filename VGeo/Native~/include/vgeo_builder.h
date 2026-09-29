// VGeo offline virtual-geometry builder — C ABI.
//
// The builder turns an indexed triangle mesh into a cluster DAG (Nanite-style) and
// serialises it into a single self-contained "VG blob" whose layout is documented in
// Documentation~/DataFormat.md and mirrored by:
//   Runtime/Scripts/Data/VgFormat.cs      (C#)
//   Runtime/ShaderLibrary/VgFormat.hlsl    (HLSL)
// Any change here must bump UNVG_FORMAT_VERSION and be mirrored in both files.
#pragma once

#include <stdint.h>

#ifdef _WIN32
#define UNVG_API extern "C" __declspec(dllexport)
#else
#define UNVG_API extern "C" __attribute__((visibility("default")))
#endif

#define UNVG_FORMAT_VERSION 2u
#define UNVG_MAGIC 0x47564E55u // 'UNVG'

enum UnvgBuildFlags
{
	UNVG_BUILD_PERMISSIVE = 1u << 0,        // allow collapses across unprotected attribute seams
	UNVG_BUILD_SLOPPY_FALLBACK = 1u << 1,   // sloppy simplification when a group gets stuck
	UNVG_BUILD_KEEP_TANGENTS = 1u << 2,     // encode tangents (otherwise derived in shader)
	UNVG_BUILD_KEEP_UV1 = 1u << 3,          // encode lightmap UVs
	UNVG_BUILD_KEEP_COLORS = 1u << 4,       // encode vertex colors
	UNVG_BUILD_REGULARIZE = 1u << 5,        // more uniform triangle density (deformables)
	UNVG_BUILD_KEEP_EXTRA_UV = 1u << 6,     // M11: encode UnvgMeshInput::extraUv (12 halves per vertex: SpeedTree wind / LOD data)
	UNVG_BUILD_NO_SIMPLIFY = 1u << 7,       // M11: one DAG level (source clusters only): discrete LODs chosen per instance (foliage)
};

enum UnvgMeshFlags
{
	UNVG_MESH_HAS_TANGENTS = 1u << 0,
	UNVG_MESH_HAS_UV1 = 1u << 1,
	UNVG_MESH_HAS_COLORS = 1u << 2,
	UNVG_MESH_XZ_PRECISION = 1u << 3, // x and z use MeshHeader::positionPrecisionXZ (M8: heightfield grids)
	UNVG_MESH_HAS_EXTRA_UV = 1u << 4, // M11: 12 float16 per vertex after the colour (uv0.zw, uv1.zw, uv2.xyzw, uv3.xyzw)
};

enum UnvgStatus
{
	UNVG_STATUS_IDLE = 0,
	UNVG_STATUS_RUNNING = 1,
	UNVG_STATUS_DONE = 2,
	UNVG_STATUS_FAILED = 3,
	UNVG_STATUS_CANCELLED = 4,
};

#pragma pack(push, 4)

typedef struct UnvgBuildSettings
{
	uint32_t maxTriangles;     // per cluster, <= 128
	uint32_t maxVertices;      // per cluster, <= 128
	uint32_t groupSize;        // target clusters per group (8..32)
	uint32_t threadCount;      // 0 = hardware concurrency
	float simplifyRatio;       // target triangle ratio per DAG level (0.5)
	float simplifyThreshold;   // group is "stuck" if it keeps more than this ratio (0.85)
	float normalWeight;        // attribute weights for simplification
	float uvWeight;
	float colorWeight;
	int32_t positionPrecision; // quantisation step = 2^-positionPrecision; INT32_MIN = auto
	uint32_t normalBits;       // bits per octahedral component (6..15)
	uint32_t uvPrecision;      // uv step = 2^-uvPrecision (uv units)
	uint32_t pageSize;         // bytes per streaming page (16..128 KB)
	uint32_t flags;            // UnvgBuildFlags
	float sourceError;         // error of the source geometry itself (M8: HLOD nodes built from a coarser cut); floor of every LOD error
	int32_t positionPrecisionXZ; // M8: separate quantisation of x and z (grid spacing of heightfields); INT32_MIN = positionPrecision
} UnvgBuildSettings;

typedef struct UnvgMeshInput
{
	uint32_t vertexCount;
	uint32_t indexCount;
	const float* positions;          // float3, required
	const float* normals;            // float3, required
	const float* tangents;           // float4, optional
	const float* uv0;                // float2, optional
	const float* uv1;                // float2, optional
	const float* colors;             // float4, optional
	const uint32_t* indices;         // required
	const uint32_t* triangleMaterial; // per-triangle material slot, optional
	uint32_t materialCount;
	const uint8_t* vertexLock;        // per-vertex, optional: non-zero = never moved or removed by simplification (M8: tile borders)
	const float* extraUv;            // 12 floats per vertex, optional (M11): uv0.zw, uv1.zw, uv2.xyzw, uv3.xyzw
} UnvgMeshInput;

typedef struct UnvgBuildStats
{
	uint32_t sourceTriangles;
	uint32_t sourceVertices;
	uint32_t weldedVertices;
	uint32_t totalTriangles;   // all DAG levels
	uint32_t totalVertices;    // encoded (per-cluster) vertices, all levels
	uint32_t clusterCount;
	uint32_t groupCount;
	uint32_t nodeCount;
	uint32_t pageCount;
	uint32_t levelCount;
	uint32_t stuckGroups;
	uint32_t threadsUsed;
	uint64_t blobBytes;
	uint64_t geometryBytes;    // encoded vertex+index streams
	double msPrepare;
	double msDag;
	double msHierarchy;
	double msEncode;
	double msTotal;
} UnvgBuildStats;

#pragma pack(pop)

typedef struct UnvgBuilder UnvgBuilder;

UNVG_API uint32_t unvgGetFormatVersion(void);
UNVG_API void unvgDefaultSettings(UnvgBuildSettings* settings);

UNVG_API UnvgBuilder* unvgCreate(void);
UNVG_API void unvgDestroy(UnvgBuilder* builder);

// Runs the build synchronously on the calling thread (plus worker threads).
// Returns UNVG_STATUS_DONE on success. Input arrays are only read during the call.
UNVG_API int32_t unvgBuild(UnvgBuilder* builder, const UnvgMeshInput* mesh, const UnvgBuildSettings* settings);

// Thread-safe while unvgBuild is running on another thread.
UNVG_API float unvgGetProgress(const UnvgBuilder* builder);
UNVG_API void unvgCancel(UnvgBuilder* builder);

UNVG_API int32_t unvgGetStatus(const UnvgBuilder* builder);
UNVG_API const char* unvgGetError(const UnvgBuilder* builder);
UNVG_API void unvgGetStats(const UnvgBuilder* builder, UnvgBuildStats* stats);
UNVG_API uint64_t unvgGetBlobSize(const UnvgBuilder* builder);
UNVG_API int32_t unvgCopyBlob(const UnvgBuilder* builder, void* destination, uint64_t destinationSize);
