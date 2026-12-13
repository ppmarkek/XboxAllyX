// AllyFlow.Native: narrow C API over AMD ADLX. See include/allyflow_native.h.
// amdadlx64.dll is loaded dynamically by ADLXHelper, so this DLL loads on any
// machine and reports AF_ERR_ADLX_UNAVAILABLE when the AMD driver is absent.

#include "allyflow_native.h"
#include "allyflow_diag_ext.h"

#include "SDK/ADLXHelper/Windows/Cpp/ADLXHelper.h"
#include "SDK/Include/ADLXVersion.h"
#include "SDK/Include/I3DSettings3.h"
#include "SDK/Include/IPerformanceMonitoring3.h"
#include "SDK/Include/ISystem3.h"

#include <cstdio>
#include <cstring>
#include <string>

using namespace adlx;

namespace {

// Heap-allocated so ADLX is never torn down from DllMain/static destructors.
ADLXHelper* g_adlx = nullptr;
std::string g_last_error;

const char* adlx_name(ADLX_RESULT r) {
    switch (r) {
    case ADLX_OK: return "ADLX_OK";
    case ADLX_ALREADY_ENABLED: return "ADLX_ALREADY_ENABLED";
    case ADLX_ALREADY_INITIALIZED: return "ADLX_ALREADY_INITIALIZED";
    case ADLX_FAIL: return "ADLX_FAIL";
    case ADLX_INVALID_ARGS: return "ADLX_INVALID_ARGS";
    case ADLX_BAD_VER: return "ADLX_BAD_VER";
    case ADLX_UNKNOWN_INTERFACE: return "ADLX_UNKNOWN_INTERFACE";
    case ADLX_TERMINATED: return "ADLX_TERMINATED";
    case ADLX_ADL_INIT_ERROR: return "ADLX_ADL_INIT_ERROR";
    case ADLX_NOT_FOUND: return "ADLX_NOT_FOUND";
    case ADLX_INVALID_OBJECT: return "ADLX_INVALID_OBJECT";
    case ADLX_ORPHAN_OBJECTS: return "ADLX_ORPHAN_OBJECTS";
    case ADLX_NOT_SUPPORTED: return "ADLX_NOT_SUPPORTED";
    case ADLX_PENDING_OPERATION: return "ADLX_PENDING_OPERATION";
    case ADLX_GPU_INACTIVE: return "ADLX_GPU_INACTIVE";
    case ADLX_GPU_IN_USE: return "ADLX_GPU_IN_USE";
    case ADLX_TIMEOUT_OPERATION: return "ADLX_TIMEOUT_OPERATION";
    case ADLX_NOT_ACTIVE: return "ADLX_NOT_ACTIVE";
    case ADLX_RESET_NEEDED: return "ADLX_RESET_NEEDED";
    default: return "ADLX_UNKNOWN_RESULT";
    }
}

af_result fail(af_result r, const char* what, ADLX_RESULT ar) {
    char buf[256];
    std::snprintf(buf, sizeof buf, "%s: %s (%d)", what, adlx_name(ar), static_cast<int>(ar));
    g_last_error = buf;
    return r;
}

af_result fail(af_result r, const char* what) {
    g_last_error = what;
    return r;
}

// Maps an ADLX failure to the contract's result codes.
af_result from_adlx(ADLX_RESULT ar, const char* what) {
    if (ADLX_SUCCEEDED(ar)) return AF_OK;
    switch (ar) {
    case ADLX_NOT_SUPPORTED:
    case ADLX_UNKNOWN_INTERFACE: return fail(AF_ERR_NOT_SUPPORTED, what, ar);
    case ADLX_INVALID_ARGS: return fail(AF_ERR_INVALID_ARG, what, ar);
    default: return fail(AF_ERR_FAILED, what, ar);
    }
}

void copy_str(char* dst, size_t cap, const char* src) {
    if (!src) src = "";
    std::snprintf(dst, cap, "%s", src);
}

af_result write_out(char* buf, int32_t buf_len, const char* s) {
    if (!buf || buf_len <= 0) return AF_ERR_INVALID_ARG;
    size_t n = std::strlen(s);
    if (n + 1 > static_cast<size_t>(buf_len)) {
        buf[0] = '\0';
        return AF_ERR_BUFFER_TOO_SMALL;
    }
    std::memcpy(buf, s, n + 1);
    return AF_OK;
}

IADLXSystem* sys() { return g_adlx ? g_adlx->GetSystemServices() : nullptr; }

af_result get_gpu(int32_t index, IADLXGPUPtr& out) {
    if (!sys()) return AF_ERR_NOT_INITIALIZED;
    IADLXGPUListPtr list;
    ADLX_RESULT ar = sys()->GetGPUs(&list);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetGPUs");
    if (index < 0 || static_cast<adlx_uint>(index) >= list->Size())
        return fail(AF_ERR_INVALID_ARG, "gpu_index out of range");
    ar = list->At(list->Begin() + static_cast<adlx_uint>(index), &out);
    return from_adlx(ar, "IADLXGPUList::At");
}

// AFMF lives on IADLX3DSettingsServices1 and takes no GPU argument: the ADLX
// setting is system-wide. gpu_index is still validated so callers stay honest.
af_result get_afmf(int32_t gpu_index, IADLX3DAMDFluidMotionFramesPtr& out) {
    IADLXGPUPtr gpu;
    af_result r = get_gpu(gpu_index, gpu);
    if (r != AF_OK) return r;
    IADLX3DSettingsServicesPtr s3d;
    ADLX_RESULT ar = sys()->Get3DSettingsServices(&s3d);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "Get3DSettingsServices");
    IADLX3DSettingsServices1Ptr s3d1(s3d);
    if (!s3d1) return fail(AF_ERR_NOT_SUPPORTED, "IADLX3DSettingsServices1 not exposed by driver");
    ar = s3d1->GetAMDFluidMotionFrames(&out);
    return from_adlx(ar, "GetAMDFluidMotionFrames");
}

// AFMF 2.1 options live on IADLX3DAMDFluidMotionFrames1, exposed only by drivers with AFMF 2.1.
af_result get_afmf1(IADLX3DAMDFluidMotionFrames1Ptr& out) {
    IADLX3DAMDFluidMotionFramesPtr afmf;
    af_result r = get_afmf(0, afmf);
    if (r != AF_OK) return r;
    out = IADLX3DAMDFluidMotionFrames1Ptr(afmf);
    if (!out) return fail(AF_ERR_NOT_SUPPORTED, "IADLX3DAMDFluidMotionFrames1 (AFMF 2.1 options) not exposed by driver");
    return AF_OK;
}

} // namespace

extern "C" {

AF_API af_result AF_CALL af_init(void) {
    if (g_adlx) return AF_OK;
    g_last_error.clear();
    auto* h = new ADLXHelper();
    ADLX_RESULT ar = h->Initialize();
    if (ADLX_FAILED(ar)) {
        h->Terminate();
        delete h;
        return fail(AF_ERR_ADLX_UNAVAILABLE, "ADLX Initialize (amdadlx64.dll missing or driver incompatible)", ar);
    }
    g_adlx = h;
    adlx_uint gpu_count = 0;
    {
        // Scoped so the list is released while amdadlx64.dll is still loaded;
        // af_shutdown() below unloads it.
        IADLXGPUListPtr list;
        ar = sys()->GetGPUs(&list);
        if (ADLX_SUCCEEDED(ar) && list) gpu_count = list->Size();
    }
    if (gpu_count == 0) {
        af_shutdown();
        return fail(AF_ERR_NO_AMD_GPU, "ADLX reports no AMD GPU", ar);
    }
    return AF_OK;
}

AF_API void AF_CALL af_shutdown(void) {
    if (!g_adlx) return;
    g_adlx->Terminate();
    delete g_adlx;
    g_adlx = nullptr;
}

AF_API const char* AF_CALL af_result_string(af_result r) {
    switch (r) {
    case AF_OK: return "AF_OK";
    case AF_ERR_NOT_INITIALIZED: return "AF_ERR_NOT_INITIALIZED";
    case AF_ERR_ADLX_UNAVAILABLE: return "AF_ERR_ADLX_UNAVAILABLE";
    case AF_ERR_NO_AMD_GPU: return "AF_ERR_NO_AMD_GPU";
    case AF_ERR_NOT_SUPPORTED: return "AF_ERR_NOT_SUPPORTED";
    case AF_ERR_INVALID_ARG: return "AF_ERR_INVALID_ARG";
    case AF_ERR_BUFFER_TOO_SMALL: return "AF_ERR_BUFFER_TOO_SMALL";
    case AF_ERR_FAILED: return "AF_ERR_FAILED";
    default: return "AF_ERR_UNKNOWN";
    }
}

AF_API af_result AF_CALL af_last_error_message(char* buf, int32_t buf_len) {
    return write_out(buf, buf_len, g_last_error.c_str());
}

AF_API af_result AF_CALL af_get_adlx_version(char* buf, int32_t buf_len) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    return write_out(buf, buf_len, g_adlx->QueryVersion() ? g_adlx->QueryVersion() : "");
}

AF_API af_result AF_CALL af_get_gpu_count(int32_t* out_count) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out_count) return AF_ERR_INVALID_ARG;
    IADLXGPUListPtr list;
    ADLX_RESULT ar = sys()->GetGPUs(&list);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetGPUs");
    *out_count = static_cast<int32_t>(list->Size());
    return AF_OK;
}

AF_API af_result AF_CALL af_get_gpu_info(int32_t gpu_index, af_gpu_info* out) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out) return AF_ERR_INVALID_ARG;
    IADLXGPUPtr gpu;
    af_result r = get_gpu(gpu_index, gpu);
    if (r != AF_OK) return r;

    std::memset(out, 0, sizeof *out);
    const char* s = nullptr;
    if (ADLX_SUCCEEDED(gpu->Name(&s))) copy_str(out->name, sizeof out->name, s);
    s = nullptr;
    if (ADLX_SUCCEEDED(gpu->VendorId(&s))) copy_str(out->vendor_id, sizeof out->vendor_id, s);
    s = nullptr;
    if (ADLX_SUCCEEDED(gpu->DeviceId(&s))) copy_str(out->device_id, sizeof out->device_id, s);
    adlx_int uid = 0;
    if (ADLX_SUCCEEDED(gpu->UniqueId(&uid))) out->unique_id = uid;
    ADLX_GPU_TYPE type = GPUTYPE_UNDEFINED;
    if (ADLX_SUCCEEDED(gpu->Type(&type))) out->is_integrated = (type == GPUTYPE_INTEGRATED) ? 1 : 0;
    adlx_uint vram = 0;
    if (ADLX_SUCCEEDED(gpu->TotalVRAM(&vram))) out->vram_mb = vram;

    // Driver/Adrenalin versions exist only on IADLXGPU2 (newer drivers).
    IADLXGPU2Ptr gpu2(gpu);
    if (gpu2) {
        s = nullptr;
        if (ADLX_SUCCEEDED(gpu2->DriverVersion(&s))) copy_str(out->driver_version, sizeof out->driver_version, s);
        s = nullptr;
        if (ADLX_SUCCEEDED(gpu2->AMDSoftwareVersion(&s))) copy_str(out->adrenalin_version, sizeof out->adrenalin_version, s);
    }
    return AF_OK;
}

AF_API af_result AF_CALL af_afmf_is_supported(int32_t gpu_index, int32_t* out_supported) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out_supported) return AF_ERR_INVALID_ARG;
    IADLX3DAMDFluidMotionFramesPtr afmf;
    af_result r = get_afmf(gpu_index, afmf);
    if (r == AF_ERR_NOT_SUPPORTED) { *out_supported = 0; return AF_OK; }
    if (r != AF_OK) return r;
    adlx_bool v = false;
    ADLX_RESULT ar = afmf->IsSupported(&v);
    if (ar == ADLX_NOT_SUPPORTED) { *out_supported = 0; return AF_OK; }
    if (ADLX_FAILED(ar)) return from_adlx(ar, "AFMF IsSupported");
    *out_supported = v ? 1 : 0;
    return AF_OK;
}

AF_API af_result AF_CALL af_afmf_is_enabled(int32_t gpu_index, int32_t* out_enabled) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out_enabled) return AF_ERR_INVALID_ARG;
    IADLX3DAMDFluidMotionFramesPtr afmf;
    af_result r = get_afmf(gpu_index, afmf);
    if (r != AF_OK) return r;
    adlx_bool v = false;
    ADLX_RESULT ar = afmf->IsEnabled(&v);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "AFMF IsEnabled");
    *out_enabled = v ? 1 : 0;
    return AF_OK;
}

AF_API af_result AF_CALL af_afmf_set_enabled(int32_t gpu_index, int32_t enabled) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    IADLX3DAMDFluidMotionFramesPtr afmf;
    af_result r = get_afmf(gpu_index, afmf);
    if (r != AF_OK) return r;
    adlx_bool supported = false;
    ADLX_RESULT ar = afmf->IsSupported(&supported);
    if (ADLX_FAILED(ar) || !supported)
        return fail(AF_ERR_NOT_SUPPORTED, "AFMF not supported by installed driver", ar);
    ar = afmf->SetEnabled(enabled ? true : false);
    return from_adlx(ar, "AFMF SetEnabled");
}

AF_API af_result AF_CALL af_get_gpu_metrics(int32_t gpu_index, af_gpu_metrics* out) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out) return AF_ERR_INVALID_ARG;
    IADLXGPUPtr gpu;
    af_result r = get_gpu(gpu_index, gpu);
    if (r != AF_OK) return r;

    IADLXPerformanceMonitoringServicesPtr perf;
    ADLX_RESULT ar = sys()->GetPerformanceMonitoringServices(&perf);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetPerformanceMonitoringServices");
    IADLXGPUMetricsSupportPtr support;
    ar = perf->GetSupportedGPUMetrics(gpu, &support);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetSupportedGPUMetrics");
    IADLXGPUMetricsPtr m;
    ar = perf->GetCurrentGPUMetrics(gpu, &m);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetCurrentGPUMetrics");

    std::memset(out, 0, sizeof *out);
    adlx_bool sup = false;
    adlx_double d = 0;
    adlx_int i = 0;
    if (ADLX_SUCCEEDED(support->IsSupportedGPUUsage(&sup)) && sup && ADLX_SUCCEEDED(m->GPUUsage(&d))) {
        out->has_usage = 1; out->usage_percent = d;
    }
    sup = false;
    if (ADLX_SUCCEEDED(support->IsSupportedGPUTemperature(&sup)) && sup && ADLX_SUCCEEDED(m->GPUTemperature(&d))) {
        out->has_temperature = 1; out->temperature_c = d;
    }
    sup = false;
    if (ADLX_SUCCEEDED(support->IsSupportedGPUPower(&sup)) && sup && ADLX_SUCCEEDED(m->GPUPower(&d))) {
        out->has_power = 1; out->power_w = d;
    }
    sup = false;
    if (ADLX_SUCCEEDED(support->IsSupportedGPUClockSpeed(&sup)) && sup && ADLX_SUCCEEDED(m->GPUClockSpeed(&i))) {
        out->has_clock = 1; out->clock_mhz = i;
    }
    adlx_int64 ts = 0;
    if (ADLX_SUCCEEDED(m->TimeStamp(&ts))) out->timestamp_ms = ts;
    return AF_OK;
}

AF_API af_result AF_CALL af_get_current_fps(int32_t* out_fps) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out_fps) return AF_ERR_INVALID_ARG;
    *out_fps = -1;
    IADLXPerformanceMonitoringServicesPtr perf;
    ADLX_RESULT ar = sys()->GetPerformanceMonitoringServices(&perf);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetPerformanceMonitoringServices");
    IADLXFPSPtr fps;
    ar = perf->GetCurrentFPS(&fps);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "GetCurrentFPS");
    if (!fps) return fail(AF_ERR_NOT_SUPPORTED, "GetCurrentFPS returned no sample");
    adlx_int v = -1;
    ar = fps->FPS(&v);
    if (ADLX_FAILED(ar)) return from_adlx(ar, "IADLXFPS::FPS");
    if (v <= 0) return fail(AF_ERR_NOT_SUPPORTED, "FPS not reported (no full-screen 3D application)");
    *out_fps = static_cast<int32_t>(v);
    return AF_OK;
}

AF_API af_result AF_CALL af_afmf_get_tuning(af_afmf_tuning* out) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out) return AF_ERR_INVALID_ARG;
    out->algorithm_supported = 0;
    out->algorithm = out->search_mode = out->performance_mode = out->fast_motion_response = -1;
    IADLX3DAMDFluidMotionFrames1Ptr afmf1;
    af_result r = get_afmf1(afmf1);
    if (r != AF_OK) return r;

    adlx_bool supported = false;
    if (ADLX_SUCCEEDED(afmf1->IsSupportedAlgorithm(&supported)) && supported) {
        out->algorithm_supported = 1;
        ADLX_AFMF_ALGORITHM alg = AFMF_ALGORITHM_AUTO;
        if (ADLX_SUCCEEDED(afmf1->GetAlgorithm(&alg))) out->algorithm = alg;
    }
    ADLX_AFMF_SEARCH_MODE_TYPE sm = AFMF_SEARCH_MODE_AUTO;
    if (ADLX_SUCCEEDED(afmf1->GetSearchMode(&sm))) out->search_mode = sm;
    ADLX_AFMF_PERFORMANCE_MODE_TYPE pm = AFMF_PERFORMANCE_MODE_AUTO;
    if (ADLX_SUCCEEDED(afmf1->GetPerformanceMode(&pm))) out->performance_mode = pm;
    ADLX_AFMF_FAST_MOTION_RESP fm = AFMF_RESP_REPEAT_FRAMES;
    if (ADLX_SUCCEEDED(afmf1->GetFastMotionResponse(&fm))) out->fast_motion_response = fm;
    return AF_OK;
}

AF_API af_result AF_CALL af_afmf_set_tuning(const af_afmf_tuning* desired) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!desired) return AF_ERR_INVALID_ARG;
    if (desired->algorithm > 2 || desired->search_mode > 2 || desired->performance_mode > 2 || desired->fast_motion_response > 1)
        return fail(AF_ERR_INVALID_ARG, "AFMF tuning value out of range");
    IADLX3DAMDFluidMotionFrames1Ptr afmf1;
    af_result r = get_afmf1(afmf1);
    if (r != AF_OK) return r;

    // Every requested field is written even if an earlier one fails; the first failure is reported.
    af_result first = AF_OK;
    auto keep = [&first](af_result rr) { if (first == AF_OK && rr != AF_OK) first = rr; };
    if (desired->algorithm >= 0) {
        adlx_bool supported = false;
        if (ADLX_FAILED(afmf1->IsSupportedAlgorithm(&supported)) || !supported)
            keep(fail(AF_ERR_NOT_SUPPORTED, "AFMF algorithm cannot be chosen on this driver"));
        else
            keep(from_adlx(afmf1->SetAlgorithm(static_cast<ADLX_AFMF_ALGORITHM>(desired->algorithm)), "AFMF SetAlgorithm"));
    }
    if (desired->search_mode >= 0)
        keep(from_adlx(afmf1->SetSearchMode(static_cast<ADLX_AFMF_SEARCH_MODE_TYPE>(desired->search_mode)), "AFMF SetSearchMode"));
    if (desired->performance_mode >= 0)
        keep(from_adlx(afmf1->SetPerformanceMode(static_cast<ADLX_AFMF_PERFORMANCE_MODE_TYPE>(desired->performance_mode)),
                       "AFMF SetPerformanceMode"));
    if (desired->fast_motion_response >= 0)
        keep(from_adlx(afmf1->SetFastMotionResponse(static_cast<ADLX_AFMF_FAST_MOTION_RESP>(desired->fast_motion_response)),
                       "AFMF SetFastMotionResponse"));
    return first;
}

// ---- Diagnostic extension (allyflow_diag_ext.h) ----

AF_API af_result AF_CALL af_diag_afmf_ext(af_afmf_ext* out) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    if (!out) return AF_ERR_INVALID_ARG;
    std::memset(out, 0, sizeof *out);
    IADLX3DAMDFluidMotionFramesPtr afmf;
    af_result r = get_afmf(0, afmf);
    if (r != AF_OK) return r;
    IADLX3DAMDFluidMotionFrames1Ptr afmf1(afmf);
    if (!afmf1) return AF_OK;  // has_afmf1 = 0
    out->has_afmf1 = 1;

    adlx_bool b = false;
    out->algorithm_supported_rc = afmf1->IsSupportedAlgorithm(&b);
    out->algorithm_supported = b ? 1 : 0;
    ADLX_AFMF_ALGORITHM alg = AFMF_ALGORITHM_AUTO;
    out->algorithm_rc = (out->algorithm_supported_rc == ADLX_OK && b) ? afmf1->GetAlgorithm(&alg) : ADLX_NOT_SUPPORTED;
    out->algorithm = alg;
    ADLX_AFMF_SEARCH_MODE_TYPE sm = AFMF_SEARCH_MODE_AUTO;
    out->search_mode_rc = afmf1->GetSearchMode(&sm);
    out->search_mode = sm;
    ADLX_AFMF_PERFORMANCE_MODE_TYPE pm = AFMF_PERFORMANCE_MODE_AUTO;
    out->performance_mode_rc = afmf1->GetPerformanceMode(&pm);
    out->performance_mode = pm;
    ADLX_AFMF_FAST_MOTION_RESP fm = AFMF_RESP_REPEAT_FRAMES;
    out->fast_motion_response_rc = afmf1->GetFastMotionResponse(&fm);
    out->fast_motion_response = fm;
    return AF_OK;
}

AF_API af_result AF_CALL af_diag_interfaces(int32_t gpu_index, char* buf, int32_t buf_len) {
    if (!g_adlx) return AF_ERR_NOT_INITIALIZED;
    std::string s;
    auto add = [&s](const char* name, bool present) {
        s += name; s += present ? "=1;" : "=0;";
    };
    IADLXSystem* system = sys();
    add("IADLXSystem1", IADLXSystem1Ptr(system) != nullptr);
    add("IADLXSystem2", IADLXSystem2Ptr(system) != nullptr);
    add("IADLXSystem3", IADLXSystem3Ptr(system) != nullptr);

    IADLX3DSettingsServicesPtr s3d;
    bool has3d = ADLX_SUCCEEDED(system->Get3DSettingsServices(&s3d)) && s3d;
    add("IADLX3DSettingsServices", has3d);
    add("IADLX3DSettingsServices1", has3d && IADLX3DSettingsServices1Ptr(s3d) != nullptr);
    add("IADLX3DSettingsServices2", has3d && IADLX3DSettingsServices2Ptr(s3d) != nullptr);
    add("IADLX3DSettingsServices3", has3d && IADLX3DSettingsServices3Ptr(s3d) != nullptr);

    IADLX3DAMDFluidMotionFramesPtr afmf;
    IADLX3DSettingsServices1Ptr s3d1(s3d);
    bool hasAfmf = s3d1 && ADLX_SUCCEEDED(s3d1->GetAMDFluidMotionFrames(&afmf)) && afmf;
    add("IADLX3DAMDFluidMotionFrames", hasAfmf);
    add("IADLX3DAMDFluidMotionFrames1", hasAfmf && IADLX3DAMDFluidMotionFrames1Ptr(afmf) != nullptr);

    IADLXPerformanceMonitoringServicesPtr perf;
    add("IADLXPerformanceMonitoringServices",
        ADLX_SUCCEEDED(system->GetPerformanceMonitoringServices(&perf)) && perf);

    if (gpu_index >= 0) {
        IADLXGPUPtr gpu;
        af_result r = get_gpu(gpu_index, gpu);
        if (r != AF_OK) return r;
        add("IADLXGPU1", IADLXGPU1Ptr(gpu) != nullptr);
        add("IADLXGPU2", IADLXGPU2Ptr(gpu) != nullptr);
        add("IADLXGPU3", IADLXGPU3Ptr(gpu) != nullptr);
        IADLXGPUMetricsSupportPtr ms;
        bool hasMs = perf && ADLX_SUCCEEDED(perf->GetSupportedGPUMetrics(gpu, &ms)) && ms;
        add("IADLXGPUMetricsSupport", hasMs);
        add("IADLXGPUMetricsSupport1", hasMs && IADLXGPUMetricsSupport1Ptr(ms) != nullptr);
        add("IADLXGPUMetricsSupport2", hasMs && IADLXGPUMetricsSupport2Ptr(ms) != nullptr);
        add("IADLXGPUMetricsSupport3", hasMs && IADLXGPUMetricsSupport3Ptr(ms) != nullptr);
    }
    return write_out(buf, buf_len, s.c_str());
}

AF_API const char* AF_CALL af_diag_sdk_version(void) {
    return STRING_EXPAND(ADLX_VER_MAJOR) "." STRING_EXPAND(ADLX_VER_MINOR) "."
           STRING_EXPAND(ADLX_VER_RELEASE) "." STRING_EXPAND(ADLX_VER_BUILD_NUM);
}

AF_API const char* AF_CALL af_diag_adlx_result_name(int32_t r) {
    return adlx_name(static_cast<ADLX_RESULT>(r));
}

} // extern "C"
