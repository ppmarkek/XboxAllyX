/*
 * AllyFlow.Native — narrow C API over AMD ADLX.
 * CONTRACT shared between native/ (implementation) and src/AllyFlow.Core/Interop (P/Invoke).
 * Changing signatures requires coordinator approval.
 *
 * Rules:
 *  - All strings are UTF-8, NUL-terminated, written into caller-provided buffers.
 *  - All functions are safe to call before af_init(); they return AF_ERR_NOT_INITIALIZED.
 *  - Not thread-safe: the caller serializes calls.
 *  - gpu_index is 0-based in ADLX GPU list order.
 */
#ifndef ALLYFLOW_NATIVE_H
#define ALLYFLOW_NATIVE_H

#include <stdint.h>

#ifdef _WIN32
#  ifdef ALLYFLOW_NATIVE_EXPORTS
#    define AF_API __declspec(dllexport)
#  else
#    define AF_API __declspec(dllimport)
#  endif
#  define AF_CALL __cdecl
#else
#  define AF_API
#  define AF_CALL
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef enum af_result {
    AF_OK                    = 0,
    AF_ERR_NOT_INITIALIZED   = 1,
    AF_ERR_ADLX_UNAVAILABLE  = 2,  /* amdadlx64.dll missing or init failed */
    AF_ERR_NO_AMD_GPU        = 3,
    AF_ERR_NOT_SUPPORTED     = 4,  /* interface/feature not exposed by installed driver */
    AF_ERR_INVALID_ARG       = 5,
    AF_ERR_BUFFER_TOO_SMALL  = 6,
    AF_ERR_FAILED            = 7   /* any other ADLX failure; see af_last_error_message */
} af_result;

typedef struct af_gpu_info {
    char     name[128];
    char     vendor_id[16];       /* as reported by ADLX, e.g. "1002" */
    char     device_id[16];
    char     driver_version[64];
    char     adrenalin_version[64];
    int32_t  unique_id;
    int32_t  is_integrated;       /* 1 = APU / iGPU */
    int64_t  vram_mb;
} af_gpu_info;

typedef struct af_gpu_metrics {
    /* Each value is valid only if the matching has_* flag is 1. */
    int32_t has_usage;        double usage_percent;
    int32_t has_temperature;  double temperature_c;
    int32_t has_power;        double power_w;        /* GPU/chip power, NOT whole-system */
    int32_t has_clock;        int32_t clock_mhz;
    int64_t timestamp_ms;     /* ADLX timestamp */
} af_gpu_metrics;

/* Lifecycle */
AF_API af_result   AF_CALL af_init(void);
AF_API void        AF_CALL af_shutdown(void);
AF_API const char* AF_CALL af_result_string(af_result r);
/* Writes the last ADLX error detail for this process. */
AF_API af_result   AF_CALL af_last_error_message(char* buf, int32_t buf_len);
AF_API af_result   AF_CALL af_get_adlx_version(char* buf, int32_t buf_len);

/* Adapters */
AF_API af_result AF_CALL af_get_gpu_count(int32_t* out_count);
AF_API af_result AF_CALL af_get_gpu_info(int32_t gpu_index, af_gpu_info* out_info);

/* AMD Fluid Motion Frames (IADLX3DAMDFluidMotionFrames). System-wide global 3D setting:
 * ADLX exposes no per-GPU or per-game scope; gpu_index is only validated. */
AF_API af_result AF_CALL af_afmf_is_supported(int32_t gpu_index, int32_t* out_supported);
AF_API af_result AF_CALL af_afmf_is_enabled(int32_t gpu_index, int32_t* out_enabled);
AF_API af_result AF_CALL af_afmf_set_enabled(int32_t gpu_index, int32_t enabled);

/* Performance monitoring (IADLXPerformanceMonitoringServices). */
AF_API af_result AF_CALL af_get_gpu_metrics(int32_t gpu_index, af_gpu_metrics* out_metrics);

/* FPS of the full-screen 3D application as counted by the AMD driver (IADLXPerformanceMonitoringServices::GetCurrentFPS,
 * the metric behind the AMD Software overlay). The driver reports it only while a game runs full screen; otherwise
 * AF_ERR_NOT_SUPPORTED. Whether it includes AFMF frames is to be confirmed on the device. */
AF_API af_result AF_CALL af_get_current_fps(int32_t* out_fps);

/* AFMF 2.1 tuning (IADLX3DAMDFluidMotionFrames1), system-wide like AFMF itself. Values mirror the ADLX enums:
 *   algorithm            0 auto, 1 enhanced, 2 standard
 *   search_mode          0 auto, 1 standard, 2 high (larger motion search, for fast motion)
 *   performance_mode     0 auto, 1 quality, 2 performance
 *   fast_motion_response 0 repeat frames, 1 blended frames
 * In af_afmf_get_tuning a field the driver does not report is -1. In af_afmf_set_tuning a field set to -1 is left
 * unchanged; algorithm_supported is ignored. Both return AF_ERR_NOT_SUPPORTED when the driver does not expose AFMF 2.1. */
typedef struct af_afmf_tuning {
    int32_t algorithm_supported;  /* 1 if the algorithm can be chosen */
    int32_t algorithm;
    int32_t search_mode;
    int32_t performance_mode;
    int32_t fast_motion_response;
} af_afmf_tuning;

AF_API af_result AF_CALL af_afmf_get_tuning(af_afmf_tuning* out_tuning);
AF_API af_result AF_CALL af_afmf_set_tuning(const af_afmf_tuning* desired);

#ifdef __cplusplus
}
#endif

#endif /* ALLYFLOW_NATIVE_H */
