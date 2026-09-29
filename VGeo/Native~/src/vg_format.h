// Binary layout of the VG blob. Mirrored by Runtime/Scripts/Data/VgFormat.cs and
// Runtime/ShaderLibrary/VgFormat.hlsl — keep all three in sync (see Documentation~/DataFormat.md).
#pragma once

#include <stdint.h>

namespace unvg
{

#pragma pack(push, 4)

// Blob starts with this header; every table offset is in bytes from the blob start.
struct MeshHeader // 256 bytes
{
	uint32_t magic;
	uint32_t version;
	uint32_t headerSize;
	uint32_t meshFlags; // UnvgMeshFlags

	uint32_t clusterCount;
	uint32_t groupCount;
	uint32_t nodeCount;
	uint32_t pageCount;

	uint32_t levelCount;
	uint32_t materialCount;
	uint32_t rootPageCount; // pages [0, rootPageCount) must always be resident
	uint32_t pageSize;

	int32_t positionPrecision; // positions stored as round(p * 2^positionPrecision)
	uint32_t uvPrecision;      // uvs stored as round(uv * 2^uvPrecision)
	uint32_t normalBits;       // octahedral bits per component
	uint32_t maxClusterTriangles;

	float aabbMin[3];
	float lodRootError; // simplified error of the coarsest group (FLT_MAX if terminal)
	float aabbMax[3];
	float boundsRadius;

	uint32_t sourceTriangles;
	uint32_t sourceVertices;
	uint32_t totalTriangles;
	uint32_t totalVertices;

	uint32_t groupTableOffset;
	uint32_t nodeTableOffset;
	uint32_t pageTableOffset;
	uint32_t pageDepsOffset;

	uint32_t levelTableOffset;
	uint32_t pageDataOffset;
	uint32_t pageDepsCount;
	uint32_t blobSize;

	uint32_t rootNodeCount;    // nodes [0, rootNodeCount) are hierarchy roots (one per DAG level)
	uint32_t streamDataOffset; // blob offset of the first streamable page (= blobSize when every page is a root page)
	uint32_t tangentAngleBits; // tangent angle bits (v2: 8), plus one sign bit
	int32_t positionPrecisionXZ; // x and z stored as round(p * 2^positionPrecisionXZ) when UNVG_MESH_XZ_PRECISION (M8)
	uint32_t reserved[24];
};
static_assert(sizeof(MeshHeader) == 256, "MeshHeader must be 256 bytes");

// Always-resident per-group record. Groups are numbered in page order so each page owns a
// contiguous group range and each group a contiguous (global) cluster range.
struct Group // 48 bytes
{
	float center[3]; // LOD sphere of the group (conservative, monotonic); also used for culling
	float radius;
	float error;     // simplified error: error of the clusters produced *from* this group (FLT_MAX = never coarsen)
	uint32_t depth;  // DAG level this group was formed at (0 = source clusters)
	uint32_t pageIndex;
	uint32_t firstCluster; // global cluster index
	uint32_t clusterCount;
	uint32_t pageClusterOffset; // index of the first cluster inside its page
	uint32_t flags;             // bit0: terminal (simplification got stuck)
	uint32_t reserved;
};
static_assert(sizeof(Group) == 48, "Group must be 48 bytes");

// BVH over groups: a forest with one tree per DAG level, roots are nodes [0, levelCount).
struct Node // 32 bytes
{
	float center[3];
	float radius;
	float error;        // max group error in subtree (for traversal: descend while projected error > threshold)
	uint32_t childOffset;
	uint32_t childCount;
	int32_t group;      // leaf: group index, internal: -1
};
static_assert(sizeof(Node) == 32, "Node must be 32 bytes");

struct Page // 32 bytes
{
	uint32_t dataOffset; // bytes from MeshHeader::pageDataOffset
	uint32_t dataSize;
	uint32_t firstGroup;
	uint32_t groupCount;
	uint32_t firstCluster;
	uint32_t clusterCount;
	uint32_t depsOffset; // into page deps table (uint32 page indices): pages that must be resident before this one
	uint32_t depsCount;
};
static_assert(sizeof(Page) == 32, "Page must be 32 bytes");

struct Level // 16 bytes
{
	uint32_t triangles;
	uint32_t clusters;
	uint32_t groups;
	uint32_t reserved;
};

// --- inside a page -------------------------------------------------------------------------

struct PageHeader // 16 bytes
{
	uint32_t clusterCount;
	uint32_t clusterHeaderOffset; // bytes from page start
	uint32_t geometryOffset;      // bytes from page start
	uint32_t dataSize;
};

// Fixed-size cluster header (64 bytes = 4 x uint4) at PageHeader::clusterHeaderOffset. Everything
// the rasterisers need for positions and indices sits in words 4-9 (one Load4 + one Load2).
struct ClusterHeader
{
	float cullCenter[3]; // precise bounds for culling (mesh space)
	float cullRadius;

	uint32_t counts;  // vertexCount - 1 (7) | triangleCount - 1 (7) << 7 | material (8) << 14 | lodLevel (6) << 22 | flags (4) << 28
	uint32_t bits;    // bx (5) | by (5) << 5 | bz (5) << 10 | index base bits (3) << 15 | index delta bits (3) << 18 | vertex stride bits (9) << 21
	uint32_t offsets; // vertex data offset / 4 (15) | index data offset / 4 (15) << 15, page-relative
	int32_t posMin[3];

	int32_t uv0Min[2];
	uint32_t uvBits; // u0x (5) | u0y (5) << 5 | u1x (5) << 10 | u1y (5) << 15
	uint32_t cone;   // meshopt cone: axis s8 x | y << 8 | z << 16 | cutoff s8 << 24
	uint32_t group;        // mesh-relative group this cluster belongs to
	uint32_t refinedGroup; // mesh-relative group it was simplified from (0xFFFFFFFF = source cluster)
};
static_assert(sizeof(ClusterHeader) == 64, "ClusterHeader must be 64 bytes");

#pragma pack(pop)

enum ClusterFlags : uint32_t
{
	CLUSTER_FLAG_NONE = 0,
};

enum GroupFlags : uint32_t
{
	GROUP_FLAG_TERMINAL = 1u << 0,
};

static const uint32_t kInvalid = 0xFFFFFFFFu;

} // namespace unvg
