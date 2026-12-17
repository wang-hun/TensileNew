cmake_minimum_required(VERSION 3.20)
project(ShapeTemplateNative LANGUAGES CXX)

set(OPENCV_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/opencv")
set(OPENCV_INCLUDE_DIR "${OPENCV_ROOT}/includes")
set(OPENCV_IMPORT_LIB "${OPENCV_ROOT}/lib/opencv_world4130.lib")

if(NOT EXISTS "${OPENCV_INCLUDE_DIR}/opencv2/core.hpp" OR NOT EXISTS "${OPENCV_IMPORT_LIB}")
    message(FATAL_ERROR "The bundled OpenCV 4.13 x64 headers/import library are missing.")
endif()

add_library(ShapeTemplateNative SHARED
    bridge.cpp
    circle_bridge.cpp
    third_party/shape_based_matching/line2Dup.cpp
    third_party/ED_Lib/ED.cpp
    third_party/ED_Lib/EDPF.cpp
    third_party/ED_Lib/EDLines.cpp
    third_party/ED_Lib/EDCircles.cpp
    third_party/ED_Lib/EDColor.cpp
    third_party/ED_Lib/NFA.cpp)
target_compile_features(ShapeTemplateNative PRIVATE cxx_std_17)
target_include_directories(ShapeTemplateNative PRIVATE
    third_party/shape_based_matching
    third_party/shape_based_matching/MIPP
    third_party/ED_Lib
    "${OPENCV_INCLUDE_DIR}")
target_link_libraries(ShapeTemplateNative PRIVATE "${OPENCV_IMPORT_LIB}")
target_compile_definitions(ShapeTemplateNative PRIVATE MIPP_NO_INTRINSICS)
set_target_properties(ShapeTemplateNative PROPERTIES
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin")

add_custom_command(TARGET ShapeTemplateNative POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
        "${OPENCV_ROOT}/runtime/opencv_world4130.dll"
        "$<TARGET_FILE_DIR:ShapeTemplateNative>/opencv_world4130.dll")

enable_testing()
add_executable(ShapeTemplateNativeModelSmoke
    native_model_smoke.cpp
    third_party/shape_based_matching/line2Dup.cpp)
target_compile_features(ShapeTemplateNativeModelSmoke PRIVATE cxx_std_17)
target_include_directories(ShapeTemplateNativeModelSmoke PRIVATE
    third_party/shape_based_matching
    third_party/shape_based_matching/MIPP
    "${OPENCV_INCLUDE_DIR}")
target_link_libraries(ShapeTemplateNativeModelSmoke PRIVATE ShapeTemplateNative "${OPENCV_IMPORT_LIB}")
target_compile_definitions(ShapeTemplateNativeModelSmoke PRIVATE MIPP_NO_INTRINSICS)
add_custom_command(TARGET ShapeTemplateNativeModelSmoke POST_BUILD
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
        "$<TARGET_FILE:ShapeTemplateNative>"
        "$<TARGET_FILE_DIR:ShapeTemplateNativeModelSmoke>/ShapeTemplateNative.dll"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different
        "${OPENCV_ROOT}/runtime/opencv_world4130.dll"
        "$<TARGET_FILE_DIR:ShapeTemplateNativeModelSmoke>/opencv_world4130.dll")
add_test(NAME ShapeTemplateNativeModelSmoke COMMAND ShapeTemplateNativeModelSmoke)
