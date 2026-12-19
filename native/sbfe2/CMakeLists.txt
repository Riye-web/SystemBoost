# Copied by build/windows/sync_engine2.ps1 from engine commit df287dbbae447f68d2780a444bf637a7d14f396d (without the measurement harness).
# SB Frame Engine 2.0: the frame generation engine the app starts (sb_framegen.exe + shaders\*.cso).
cmake_minimum_required(VERSION 3.20)
project(sbfe2 LANGUAGES CXX)

#   cmake -S native/sbfe2 -B build/sbfe2 -G "Visual Studio 17 2022" -A x64
#   cmake --build build/sbfe2 --config Release
# Outputs: sb_framegen.exe (the live program), sbfe2_tests.exe (pure modules), sbfe2_livetest.exe

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

set(SBFE2_CORE
    src/gpu/GpuKit.cpp
    src/engine/Engine.cpp
    src/motion/BlockMotion.cpp
    src/motion/FlowMotion.cpp
    src/interp/Generators.cpp)

add_library(sbfe2_core STATIC ${SBFE2_CORE})
target_link_libraries(sbfe2_core PUBLIC d3d11 dxgi d3dcompiler)

# the live program: same name, options and stdout lines as the engine the app starts
add_library(sbfe2_live STATIC src/live/Session.cpp src/live/Overlay.cpp src/live/Pointer.cpp src/live/Capture.cpp
    src/live/System.cpp src/live/Bench.cpp)
target_link_libraries(sbfe2_live PUBLIC sbfe2_core dcomp dwmapi user32 gdi32 ole32 windowsapp)
add_executable(sb_framegen src/live/main.cpp src/live/sb_framegen.rc)
target_link_libraries(sb_framegen PRIVATE sbfe2_live)

add_executable(sbfe2_tests tests/unit_tests.cpp)
# the whole live path with a made-up source on the CPU renderer, on a desktop of its own (nothing visible)
add_executable(sbfe2_livetest tests/live_test.cpp)
target_link_libraries(sbfe2_livetest PRIVATE sbfe2_live)

foreach(T sbfe2_core sbfe2_live sb_framegen sbfe2_tests sbfe2_livetest)
    target_compile_definitions(${T} PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00)
    if(MSVC)
        target_compile_options(${T} PRIVATE /W4 /permissive- /EHsc /utf-8 /MP)
        set_property(TARGET ${T} PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
    endif()
endforeach()

# shaders: fxc cs_5_0, /WX. "name__DEF" = permutation with DEF defined.
file(GLOB FXC_CANDIDATES "C:/Program Files (x86)/Windows Kits/10/bin/10.*/x64/fxc.exe")
list(SORT FXC_CANDIDATES ORDER DESCENDING)
list(GET FXC_CANDIDATES 0 FXC)
set(ENGINE_SHADERS sb2_luma sb2_down2 sb2_blk_search sb2_blk_median sb2_blk_split sb2_fb_conf sb2_fld_negate
    sb2_flow_coarse sb2_flow_patch sb2_flow_densify sb2_flow_smooth sb2_fuse sb2_region sb2_region_blur
    sb2_blend sb2_interp sb2_extrap sb2_synth
    sb2_present_vs sb2_present_ps
    sb2_blend__SB_OUT_FLOAT sb2_interp__SB_OUT_FLOAT sb2_extrap__SB_OUT_FLOAT sb2_synth__SB_OUT_FLOAT)
set(HARNESS_SHADERS)
set(CSO_FILES)
set(OUTDIR ${CMAKE_BINARY_DIR}/$<CONFIG>/shaders)
foreach(S ${ENGINE_SHADERS} ${HARNESS_SHADERS})
    string(FIND "${S}" "__" P)
    if(P GREATER -1)
        string(SUBSTRING "${S}" 0 ${P} STEM)
        math(EXPR P2 "${P} + 2")
        string(SUBSTRING "${S}" ${P2} -1 DEF)
        set(DEFS /D ${DEF}=1)
    else()
        set(STEM ${S})
        set(DEFS)
    endif()
    if(S MATCHES "^sb2h_")
        set(SRC ${CMAKE_SOURCE_DIR}/harness/shaders/${STEM}.hlsl)
    else()
        set(SRC ${CMAKE_SOURCE_DIR}/shaders/${STEM}.hlsl)
    endif()
    set(OUT ${OUTDIR}/${S}.cso)
    set(PROFILE cs_5_0)
    if(S MATCHES "_vs$")
        set(PROFILE vs_5_0)
    elseif(S MATCHES "_ps$")
        set(PROFILE ps_5_0)
    endif()
    add_custom_command(OUTPUT ${OUT}
        COMMAND ${CMAKE_COMMAND} -E make_directory ${OUTDIR}
        COMMAND ${FXC} /nologo /T ${PROFILE} /E main /O3 /WX ${DEFS} /I ${CMAKE_SOURCE_DIR}/shaders /Fo ${OUT} ${SRC}
        DEPENDS ${SRC} ${CMAKE_SOURCE_DIR}/shaders/sb2_common.hlsli ${CMAKE_SOURCE_DIR}/shaders/sb2_out.hlsli
        COMMENT "fxc ${S}")
    list(APPEND CSO_FILES ${OUT})
endforeach()
add_custom_target(sbfe2_shaders ALL DEPENDS ${CSO_FILES})
foreach(T sb_framegen sbfe2_livetest)
    add_dependencies(${T} sbfe2_shaders)
endforeach()
