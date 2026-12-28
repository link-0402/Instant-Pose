cmake_minimum_required(VERSION 3.24)
project(InstantPoseReShade LANGUAGES CXX RC)
if(NOT WIN32 OR NOT MSVC OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "Use MSVC with an x64 Windows toolchain")
endif()
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
add_compile_definitions(NOMINMAX WIN32_LEAN_AND_MEAN _CRT_SECURE_NO_WARNINGS)
# version.rc carries the file version ReShade shows for the add-on.
add_library(InstantPoseReShade SHARED src/addon.cpp src/depth.cpp src/preview.cpp src/link.cpp src/still.cpp src/version.rc)
target_compile_definitions(InstantPoseReShade PRIVATE WRP_RESHADE)
target_include_directories(InstantPoseReShade PRIVATE third_party/reshade third_party/imgui src)
target_compile_options(InstantPoseReShade PRIVATE "$<$<COMPILE_LANGUAGE:CXX>:/W4;/permissive-;/EHsc;/Zi>")
target_link_options(InstantPoseReShade PRIVATE /DEBUG /OPT:REF /OPT:ICF)
target_link_libraries(InstantPoseReShade PRIVATE user32 version)
set_target_properties(InstantPoseReShade PROPERTIES PREFIX "" SUFFIX ".addon64")

include(CTest)
if(BUILD_TESTING)
  add_executable(companion_tests tests/native_tests.cpp src/link.cpp)
  target_include_directories(companion_tests PRIVATE src)
  target_compile_options(companion_tests PRIVATE /W4 /EHsc)
  add_test(NAME companion_native COMMAND companion_tests)
  # The link without ReShade registration, plus test-only exports, for the managed round trip.
  add_library(wrp_link_test SHARED src/link.cpp src/still.cpp)
  target_compile_definitions(wrp_link_test PRIVATE WRP_LINK_TEST)
  target_compile_options(wrp_link_test PRIVATE /W4 /EHsc)
  # Optional ReShade compiler sources are fetched by scripts/build-companion.ps1.
  set(RESHADE_SOURCE "" CACHE PATH "Pinned ReShade 6.8.0 source for FX validation")
  if(RESHADE_SOURCE)
    file(GLOB parser_sources "${RESHADE_SOURCE}/source/effect_parser*.cpp")
    add_executable(shader_check tests/shader_check.cpp ${parser_sources}
      "${RESHADE_SOURCE}/source/effect_lexer.cpp"
      "${RESHADE_SOURCE}/source/effect_expression.cpp"
      "${RESHADE_SOURCE}/source/effect_symbol_table.cpp"
      "${RESHADE_SOURCE}/source/effect_preprocessor.cpp"
      "${RESHADE_SOURCE}/source/effect_codegen_dxbc.cpp")
    target_include_directories(shader_check PRIVATE "${RESHADE_SOURCE}/source" "${RESHADE_SOURCE}/include")
    target_compile_options(shader_check PRIVATE /EHsc /bigobj)
    target_link_libraries(shader_check PRIVATE d3dcompiler)
    # The shared vertex shader plus the depth and preview pixel shaders.
    add_test(NAME preview_shader COMMAND shader_check "${CMAKE_CURRENT_SOURCE_DIR}/shaders/InstantPose.addonfx" 3)
  endif()
endif()
install(TARGETS InstantPoseReShade RUNTIME DESTINATION .)
install(FILES shaders/InstantPose.addonfx DESTINATION reshade-shaders/Shaders/InstantPose)
install(FILES README.md THIRD-PARTY-NOTICES.md DESTINATION .)
install(FILES third_party/reshade/LICENSE.md DESTINATION licenses RENAME ReShade.txt)
install(FILES third_party/imgui/LICENSE.txt DESTINATION licenses RENAME ImGui.txt)
