cmake_minimum_required(VERSION 3.20)
project(sb_bench_scene LANGUAGES CXX)

# SystemBoost test scene: a D3D11 window that stands in for a game when measuring SystemBoost (src/main.cpp).
#   cmake -S tools/bench-scene -B tools/bench-scene/build -A x64 [-DSB_BENCH_TESTS=ON]
#   cmake --build tools/bench-scene/build --config Release
#   Output: build/Release/sb_bench_scene.exe (one file: the shader is compiled at start by d3dcompiler_47, part of Windows)
# The measurement matrix (runner/, run_matrix.ps1) is .NET and built by run_matrix.ps1.

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_executable(sb_bench_scene WIN32 src/main.cpp)
target_compile_definitions(sb_bench_scene PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00)
target_link_libraries(sb_bench_scene PRIVATE d3d11 dxgi d3dcompiler user32)

# bench_scene_test: the command line, the frame timeline and the exit line; needs no GPU and no window
option(SB_BENCH_TESTS "Build the test scene's tests" OFF)
if(SB_BENCH_TESTS)
    add_executable(bench_scene_test tests/bench_scene_test.cpp)
    target_include_directories(bench_scene_test PRIVATE src)
endif()

if(MSVC)
    target_compile_options(sb_bench_scene PRIVATE /W4 /permissive- /EHsc /utf-8)
    set_property(TARGET sb_bench_scene PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
    if(SB_BENCH_TESTS)
        target_compile_options(bench_scene_test PRIVATE /W4 /permissive- /EHsc /utf-8)
        set_property(TARGET bench_scene_test PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
    endif()
endif()
