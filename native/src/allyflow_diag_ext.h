/*
 * AllyFlow.Native diagnostic extension. NOT part of the shared contract
 * (include/allyflow_native.h); used only by allyflow-diag. Read-only.
 */
#ifndef ALLYFLOW_DIAG_EXT_H
#define ALLYFLOW_DIAG_EXT_H

#include "allyflow_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Optional AFMF parameters from IADLX3DAMDFluidMotionFrames1.
 * Each *_rc is the raw ADLX_RESULT of the getter (0 = ADLX_OK); a value is
 * meaningful only when its rc is 0. Enum values follow ADLXDefines.h. */
typedef struct af_afmf_ext {
    int32_t has_afmf1;                 /* driver exposes IADLX3DAMDFluidMotionFrames1 */
    int32_t algorithm_supported_rc;    int32_t algorithm_supported;
    int32_t algorithm_rc;              int32_t algorithm;            /* ADLX_AFMF_ALGORITHM */
    int32_t search_mode_rc;            int32_t search_mode;          /* ADLX_AFMF_SEARCH_MODE_TYPE */
    int32_t performance_mode_rc;       int32_t performance_mode;     /* ADLX_AFMF_PERFORMANCE_MODE_TYPE */
    int32_t fast_motion_response_rc;   int32_t fast_motion_response; /* ADLX_AFMF_FAST_MOTION_RESP */
} af_afmf_ext;

AF_API af_result   AF_CALL af_diag_afmf_ext(af_afmf_ext* out);

/* "Name=0|1;" pairs for interface versions exposed by the installed driver.
 * gpu_index < 0 lists only system-level interfaces. */
AF_API af_result   AF_CALL af_diag_interfaces(int32_t gpu_index, char* buf, int32_t buf_len);

/* ADLX SDK version this DLL was compiled against, e.g. "2.0.0.125". */
AF_API const char* AF_CALL af_diag_sdk_version(void);

/* Symbolic name of a raw ADLX_RESULT, e.g. "ADLX_NOT_SUPPORTED". */
AF_API const char* AF_CALL af_diag_adlx_result_name(int32_t adlx_result);

#ifdef __cplusplus
}
#endif

#endif /* ALLYFLOW_DIAG_EXT_H */
