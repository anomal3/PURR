cmake_minimum_required(VERSION 3.20)
project(vgeo_builder CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
# static CRT: the editor plugin must not depend on a VC++ redistributable
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

set(MESHOPT_DIR ${CMAKE_CURRENT_SOURCE_DIR}/third_party/meshoptimizer)
file(GLOB MESHOPT_SOURCES ${MESHOPT_DIR}/src/*.cpp)

add_library(meshopt_static STATIC ${MESHOPT_SOURCES})
target_include_directories(meshopt_static PUBLIC ${MESHOPT_DIR}/src)
set_target_properties(meshopt_static PROPERTIES POSITION_INDEPENDENT_CODE ON)

add_library(vgeo_builder SHARED src/vgeo_builder.cpp)
target_include_directories(vgeo_builder PUBLIC include PRIVATE src)
target_link_libraries(vgeo_builder PRIVATE meshopt_static)

add_executable(vgeo_cli tools/vgeo_cli.cpp)
target_include_directories(vgeo_cli PRIVATE include src ${MESHOPT_DIR}/extern ${MESHOPT_DIR}/src)
target_link_libraries(vgeo_cli PRIVATE vgeo_builder meshopt_static)

if(MSVC)
  target_compile_options(meshopt_static PRIVATE /O2 /W3)
  target_compile_options(vgeo_builder PRIVATE /O2 /W4 /EHsc /wd4127)
  target_compile_options(vgeo_cli PRIVATE /O2 /W3 /EHsc)
endif()

# The editor loads the plugin itself from a shadow copy (Editor/Build/NativeBuilder.cs), so it lives
# in a '~' folder that the asset database ignores: Unity never locks it and it can be rebuilt live.
set(VGEO_PLUGIN_DIR ${CMAKE_CURRENT_SOURCE_DIR}/../Plugins~/win-x64)
add_custom_command(TARGET vgeo_builder POST_BUILD
  COMMAND ${CMAKE_COMMAND} -E make_directory ${VGEO_PLUGIN_DIR}
  COMMAND ${CMAKE_COMMAND} -E copy $<TARGET_FILE:vgeo_builder> ${VGEO_PLUGIN_DIR}/vgeo_builder.dll)
