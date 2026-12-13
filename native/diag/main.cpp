// allyflow-diag: console diagnostic over AllyFlow.Native.
// Default mode is read-only. --toggle-test flips AFMF and restores it.

#include "allyflow_native.h"
#include "allyflow_diag_ext.h"

#include <windows.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <io.h>
#include <mutex>
#include <string>
#include <vector>

namespace {

const char* kToolVersion = "0.1.0";

// ---------- Minimal JSON writer ----------
class Json {
public:
    std::string out;
    void begin_obj(const char* key = nullptr) { open(key, '{'); }
    void end_obj() { close('}'); }
    void begin_arr(const char* key = nullptr) { open(key, '['); }
    void end_arr() { close(']'); }
    void str(const char* key, const std::string& v) { prefix(key); quote(v); }
    void num(const char* key, double v) {
        prefix(key);
        char b[64];
        std::snprintf(b, sizeof b, "%.3f", v);
        out += b;
    }
    void num(const char* key, long long v) { prefix(key); out += std::to_string(v); }
    void boolean(const char* key, bool v) { prefix(key); out += v ? "true" : "false"; }
    void null(const char* key) { prefix(key); out += "null"; }

private:
    std::vector<bool> first_;
    void prefix(const char* key) {
        if (!first_.empty()) {
            if (!first_.back()) out += ',';
            first_.back() = false;
            out += '\n';
            out.append(first_.size() * 2, ' ');
        }
        if (key) { quote(key); out += ": "; }
    }
    void open(const char* key, char c) { prefix(key); out += c; first_.push_back(true); }
    void close(char c) {
        bool empty = first_.back();
        first_.pop_back();
        if (!empty) { out += '\n'; out.append(first_.size() * 2, ' '); }
        out += c;
    }
    void quote(const std::string& s) {
        out += '"';
        for (unsigned char ch : s) {
            switch (ch) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (ch < 0x20) { char b[8]; std::snprintf(b, sizeof b, "\\u%04x", ch); out += b; }
                else out += static_cast<char>(ch);
            }
        }
        out += '"';
    }
};

// ---------- Helpers ----------
std::string last_error() {
    char b[512] = {};
    af_last_error_message(b, sizeof b);
    return b;
}

std::string utc_now() {
    SYSTEMTIME t;
    GetSystemTime(&t);
    char b[32];
    std::snprintf(b, sizeof b, "%04u-%02u-%02uT%02u:%02u:%02uZ", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond);
    return b;
}

std::string os_version() {
    typedef LONG(WINAPI * RtlGetVersionFn)(OSVERSIONINFOW*);
    auto fn = reinterpret_cast<RtlGetVersionFn>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion"));
    OSVERSIONINFOW v = {sizeof v};
    if (!fn || fn(&v) != 0) return "";
    char b[64];
    std::snprintf(b, sizeof b, "%lu.%lu.%lu", v.dwMajorVersion, v.dwMinorVersion, v.dwBuildNumber);
    return b;
}

std::string default_state_path() {
    char buf[MAX_PATH] = {};
    DWORD n = GetEnvironmentVariableA("LOCALAPPDATA", buf, MAX_PATH);
    std::string dir = (n > 0 && n < MAX_PATH) ? std::string(buf) + "\\AllyFlow" : std::string(".");
    CreateDirectoryA(dir.c_str(), nullptr);
    return dir + "\\diag-afmf-restore.txt";
}

const char* enum_name(const char* const* names, int count, int v) {
    return (v >= 0 && v < count) ? names[v] : "unknown";
}
const char* kAlgorithm[] = {"auto", "enhanced", "standard"};
const char* kSearchMode[] = {"auto", "standard", "high"};
const char* kPerfMode[] = {"auto", "quality", "performance"};
const char* kFastMotion[] = {"repeat_frames", "blended_frames"};

// ---------- Restore state file ----------
struct SavedState {
    int original = -1;
    int applied = -1;
    int gpu = -1;
    std::string created;
};

std::wstring widen(const std::string& s) {
    int n = MultiByteToWideChar(CP_ACP, 0, s.c_str(), -1, nullptr, 0);
    if (n <= 0) return L"";
    std::wstring w(static_cast<size_t>(n), L'\0');
    MultiByteToWideChar(CP_ACP, 0, s.c_str(), -1, &w[0], n);
    w.resize(static_cast<size_t>(n - 1));
    return w;
}

// Durable, atomic write: temp file, flush to disk, then rename over the target.
// A crash leaves either no file, the old file, or the complete new file.
bool write_state(const std::string& path, const SavedState& s) {
    const std::string tmp = path + ".tmp";
    FILE* f = nullptr;
    if (fopen_s(&f, tmp.c_str(), "w") != 0 || !f) return false;
    bool ok = std::fprintf(f, "original_enabled=%d\napplied_enabled=%d\ngpu_index=%d\ncreated_utc=%s\n",
                           s.original, s.applied, s.gpu, s.created.c_str()) > 0;
    ok = std::fflush(f) == 0 && ok;
    ok = _commit(_fileno(f)) == 0 && ok;
    ok = std::fclose(f) == 0 && ok;
    if (ok) {
        ok = MoveFileExW(widen(tmp).c_str(), widen(path).c_str(),
                         MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
    }
    if (!ok) DeleteFileA(tmp.c_str());
    return ok;
}

// True only if the file has every field with a valid value.
bool read_state(const std::string& path, SavedState& s) {
    FILE* f = nullptr;
    if (fopen_s(&f, path.c_str(), "r") != 0 || !f) return false;
    bool has_original = false, has_applied = false;
    char line[256];
    while (std::fgets(line, sizeof line, f)) {
        char* eq = std::strchr(line, '=');
        if (!eq) continue;
        *eq = '\0';
        std::string key = line, val = eq + 1;
        while (!val.empty() && (val.back() == '\n' || val.back() == '\r')) val.pop_back();
        if (key == "original_enabled") { s.original = std::atoi(val.c_str()); has_original = true; }
        else if (key == "applied_enabled") { s.applied = std::atoi(val.c_str()); has_applied = true; }
        else if (key == "gpu_index") s.gpu = std::atoi(val.c_str());
        else if (key == "created_utc") s.created = val;
    }
    std::fclose(f);
    return has_original && has_applied && (s.original == 0 || s.original == 1) &&
           (s.applied == 0 || s.applied == 1) && s.original != s.applied;
}

bool file_exists(const std::string& p) {
    return GetFileAttributesA(p.c_str()) != INVALID_FILE_ATTRIBUTES;
}

// Sets AFMF back to `original` and verifies by re-reading. Removes the state file on success.
bool restore_original(int gpu, int original, const std::string& path, std::string& detail) {
    int cur = -1;
    af_result r = af_afmf_is_enabled(gpu, &cur);
    if (r != AF_OK) { detail = std::string("read failed: ") + af_result_string(r) + " " + last_error(); return false; }
    if (cur != original) {
        r = af_afmf_set_enabled(gpu, original);
        if (r != AF_OK) { detail = std::string("set failed: ") + af_result_string(r) + " " + last_error(); return false; }
        Sleep(500);
        r = af_afmf_is_enabled(gpu, &cur);
        if (r != AF_OK || cur != original) { detail = "verify after restore failed"; return false; }
        detail = "restored to original";
    } else {
        detail = "already at original";
    }
    DeleteFileA(path.c_str());
    return true;
}

// Leftover file from an interrupted run (PLAN stage 3): restore only if the
// driver still holds the value this tool applied. Any other value means the
// user (or another tool) changed it since, so the file is dropped untouched.
// `action` is one of: restored, skipped_user_changed, kept.
bool resolve_leftover(int gpu, const SavedState& s, const std::string& path, std::string& action,
                      std::string& detail) {
    action = "kept";
    int cur = -1;
    af_result r = af_afmf_is_enabled(gpu, &cur);
    if (r != AF_OK) {
        detail = std::string("read failed: ") + af_result_string(r) + " " + last_error() + "; state file kept";
        return false;
    }
    if (cur != s.applied) {
        DeleteFileA(path.c_str());
        action = "skipped_user_changed";
        detail = "user changed setting, restore skipped (current=" + std::to_string(cur) +
                 ", applied=" + std::to_string(s.applied) + "); state file deleted";
        return true;
    }
    if (!restore_original(gpu, s.original, path, detail)) {
        detail += "; state file kept, next run retries";
        return false;
    }
    action = "restored";
    return true;
}

// ---------- Writer mutex ----------
// Shared with the AllyFlow app: only one process changes AFMF at a time.
const wchar_t* kWriterMutex = L"Local\\AllyFlow.AfmfWriter";
HANDLE g_writer = nullptr;

// Returns true if this process now owns the mutex. `detail` explains a refusal.
bool acquire_writer(std::string& detail) {
    if (g_writer) return true;
    HANDLE h = CreateMutexW(nullptr, FALSE, kWriterMutex);
    if (!h) {
        detail = "cannot open mutex Local\\AllyFlow.AfmfWriter (error " + std::to_string(GetLastError()) + ")";
        return false;
    }
    DWORD w = WaitForSingleObject(h, 0);
    if (w == WAIT_OBJECT_0 || w == WAIT_ABANDONED) {  // abandoned: previous owner died; we own it now
        g_writer = h;
        return true;
    }
    CloseHandle(h);
    detail = "another AllyFlow process (the app during a game session, or another allyflow-diag) "
             "is changing AFMF; close it or end the session and retry";
    return false;
}

void release_writer() {
    if (!g_writer) return;
    ReleaseMutex(g_writer);
    CloseHandle(g_writer);
    g_writer = nullptr;
}

// ---------- Ctrl+C safety ----------
std::mutex g_mx;              // serializes native calls between main and ctrl handler threads
bool g_toggle_active = false; // true while AFMF may differ from original
int g_toggle_gpu = 0;
int g_toggle_original = 0;
std::string g_state_path;

BOOL WINAPI on_console_ctrl(DWORD) {
    std::lock_guard<std::mutex> lock(g_mx);
    if (g_toggle_active) {
        std::string detail;
        bool ok = restore_original(g_toggle_gpu, g_toggle_original, g_state_path, detail);
        std::fprintf(stderr, "\nInterrupted: AFMF restore %s (%s)%s\n", ok ? "OK" : "FAILED", detail.c_str(),
                     ok ? "" : "; state file kept, next run will retry");
        g_toggle_active = false;
    }
    // No af_shutdown() here: the main thread may be inside an unlocked read-only
    // ADLX call. ExitProcess tears everything down; an owned writer mutex becomes
    // abandoned, which the next owner treats as acquired.
    ExitProcess(130);
}

int usage() {
    std::printf(
        "allyflow-diag %s\n"
        "Usage: allyflow-diag [--json <file>] [--gpu <index>] [--toggle-test] [--state-file <file>]\n"
        "  (default)      read-only report\n"
        "  --json         also write a JSON report\n"
        "  --gpu          use this ADLX GPU index instead of the first integrated one\n"
        "  --toggle-test  CHANGES the AFMF driver setting: flip, verify, restore, verify\n"
        "  --state-file   restore file (default %%LOCALAPPDATA%%\\AllyFlow\\diag-afmf-restore.txt)\n",
        kToolVersion);
    return 64;
}

} // namespace

int main(int argc, char** argv) {
    std::string json_path, state_path;
    bool toggle = false;
    int forced_gpu = -1;
    for (int i = 1; i < argc; ++i) {
        std::string a = argv[i];
        if (a == "--json" && i + 1 < argc) json_path = argv[++i];
        else if (a == "--state-file" && i + 1 < argc) state_path = argv[++i];
        else if (a == "--gpu" && i + 1 < argc) forced_gpu = std::atoi(argv[++i]);
        else if (a == "--toggle-test") toggle = true;
        else return usage();
    }
    if (state_path.empty()) state_path = default_state_path();
    g_state_path = state_path;

    SetConsoleOutputCP(CP_UTF8);
    SetConsoleCtrlHandler(on_console_ctrl, TRUE);

    int exit_code = 0;
    Json j;
    j.begin_obj();
    j.str("tool", "allyflow-diag");
    j.str("tool_version", kToolVersion);
    j.str("timestamp_utc", utc_now());
    j.str("mode", toggle ? "toggle-test" : "read-only");
    j.str("os_version", os_version());

    std::printf("allyflow-diag %s  mode=%s  %s\n", kToolVersion, toggle ? "toggle-test" : "read-only", utc_now().c_str());
    std::printf("Windows %s\n\n", os_version().c_str());

    // ---- ADLX ----
    af_result init = af_init();
    j.begin_obj("adlx");
    j.str("init_result", af_result_string(init));
    j.str("sdk_version", af_diag_sdk_version());
    char ver[128] = {};
    if (init == AF_OK && af_get_adlx_version(ver, sizeof ver) == AF_OK) j.str("runtime_version", ver);
    else j.null("runtime_version");
    if (init != AF_OK) j.str("error", last_error());
    j.end_obj();

    std::printf("ADLX: init=%s  sdk=%s  runtime=%s\n", af_result_string(init), af_diag_sdk_version(),
                init == AF_OK ? ver : "-");
    if (init != AF_OK) std::printf("  %s\n", last_error().c_str());

    const bool leftover = file_exists(state_path);
    if (init != AF_OK) {
        j.null("gpus");
        j.null("selected_gpu_index");
        j.begin_obj("afmf");
        j.str("state", "unavailable");
        j.end_obj();
        if (leftover) {
            j.begin_obj("leftover_restore");
            j.str("state_file", state_path);
            j.boolean("ok", false);
            j.str("detail", "ADLX unavailable; state file kept");
            j.end_obj();
            std::printf("WARNING: leftover restore file %s kept (ADLX unavailable)\n", state_path.c_str());
        }
        std::printf("\nAFMF state: unavailable\nIf AMD Software is installed, check AFMF manually in AMD Software > Gaming > Graphics.\n");
        exit_code = 2;
    } else {
        // ---- GPUs ----
        int32_t count = 0;
        af_get_gpu_count(&count);
        int selected = -1;
        j.begin_arr("gpus");
        std::printf("\nAMD GPUs reported by ADLX: %d\n", count);
        for (int i = 0; i < count; ++i) {
            af_gpu_info g = {};
            af_result r = af_get_gpu_info(i, &g);
            j.begin_obj();
            j.num("index", (long long)i);
            j.str("info_result", af_result_string(r));
            if (r == AF_OK) {
                j.str("name", g.name);
                j.str("vendor_id", g.vendor_id);
                j.str("device_id", g.device_id);
                j.str("driver_version", g.driver_version);
                j.str("adrenalin_version", g.adrenalin_version);
                j.num("unique_id", (long long)g.unique_id);
                j.boolean("is_integrated", g.is_integrated != 0);
                j.num("vram_mb", (long long)g.vram_mb);
                if (selected < 0 && g.is_integrated) selected = i;
                std::printf("  [%d] %s  vendor=%s device=%s  %s  vram=%lld MB\n      driver=%s  adrenalin=%s  unique_id=%d\n",
                            i, g.name, g.vendor_id, g.device_id, g.is_integrated ? "integrated" : "discrete",
                            (long long)g.vram_mb, g.driver_version[0] ? g.driver_version : "-",
                            g.adrenalin_version[0] ? g.adrenalin_version : "-", g.unique_id);
            } else {
                std::printf("  [%d] info failed: %s %s\n", i, af_result_string(r), last_error().c_str());
            }
            j.end_obj();
        }
        j.end_arr();

        const char* reason = "first integrated AMD GPU";
        if (forced_gpu >= 0) { selected = forced_gpu; reason = "--gpu argument"; }
        else if (selected < 0 && count > 0) { selected = 0; reason = "no integrated AMD GPU; first AMD GPU"; }
        j.num("selected_gpu_index", (long long)selected);
        j.str("selection_reason", reason);
        std::printf("Selected GPU: [%d] (%s)\n", selected, reason);

        // ---- Writer mutex: held from leftover restore through the toggle test ----
        std::string mutex_detail;
        const bool need_writer = leftover || toggle;
        const bool have_writer = need_writer && acquire_writer(mutex_detail);
        if (need_writer && !have_writer)
            std::printf("\nAFMF writer lock busy: %s\n", mutex_detail.c_str());

        // ---- Leftover restore from an interrupted toggle test ----
        if (leftover) {
            SavedState s;
            std::string detail, action = "kept";
            bool ok = false;
            bool corrupt = false;
            if (!have_writer) {
                detail = "writer lock busy (" + mutex_detail + "); state file kept, rerun later";
            } else if (!read_state(state_path, s)) {
                corrupt = true;
                detail = "state file is empty or corrupt; nothing restored. Check AFMF in AMD Software > Gaming > "
                         "Graphics, set it the way you want, then delete " + state_path + " and rerun";
            } else {
                ok = resolve_leftover(s.gpu >= 0 ? s.gpu : selected, s, state_path, action, detail);
            }
            j.begin_obj("leftover_restore");
            j.str("state_file", state_path);
            j.num("original_enabled", (long long)s.original);
            j.num("applied_enabled", (long long)s.applied);
            j.str("created_utc", s.created);
            j.boolean("corrupt", corrupt);
            j.str("action", action);
            j.boolean("ok", ok);
            j.str("detail", detail);
            j.end_obj();
            std::printf("\nLeftover restore file found (%s): %s [%s] - %s\n", state_path.c_str(), ok ? "OK" : "FAILED",
                        action.c_str(), detail.c_str());
            if (!ok) exit_code = 1;
        } else {
            j.null("leftover_restore");
        }

        // ---- Interfaces ----
        char ifaces[2048] = {};
        af_diag_interfaces(selected, ifaces, sizeof ifaces);
        j.begin_obj("interfaces");
        std::printf("\nADLX interfaces exposed by driver:\n ");
        for (char* p = ifaces; *p;) {
            char* semi = std::strchr(p, ';');
            if (!semi) break;
            *semi = '\0';
            char* eq = std::strchr(p, '=');
            if (eq) {
                *eq = '\0';
                bool present = eq[1] == '1';
                j.boolean(p, present);
                std::printf(" %s%s", present ? "+" : "-", p);
            }
            p = semi + 1;
        }
        std::printf("\n");
        j.end_obj();

        // ---- AFMF ----
        int32_t supported = 0, enabled = 0;
        af_result rs = af_afmf_is_supported(selected, &supported);
        af_result re = (rs == AF_OK && supported) ? af_afmf_is_enabled(selected, &enabled) : AF_ERR_NOT_SUPPORTED;
        const char* state = (rs != AF_OK || !supported || re != AF_OK) ? "unavailable" : enabled ? "on_unconfirmed" : "off";
        af_afmf_ext ext = {};
        af_result rx = af_diag_afmf_ext(&ext);

        j.begin_obj("afmf");
        j.str("scope", "global (ADLX AFMF API takes no GPU or application)");
        j.str("supported_result", af_result_string(rs));
        if (rs == AF_OK) j.boolean("is_supported", supported != 0); else j.null("is_supported");
        j.str("enabled_result", (rs == AF_OK && supported) ? af_result_string(re) : "skipped");
        if (re == AF_OK) j.boolean("is_enabled", enabled != 0); else j.null("is_enabled");
        j.str("state", state);
        j.boolean("afmf1_interface", rx == AF_OK && ext.has_afmf1);
        j.begin_obj("options");
        std::printf("\nAFMF (global setting): supported=%s enabled=%s\n",
                    rs == AF_OK ? (supported ? "yes" : "no") : af_result_string(rs),
                    re == AF_OK ? (enabled ? "yes" : "no") : "-");
        if (rx == AF_OK && ext.has_afmf1) {
            std::printf("  IADLX3DAMDFluidMotionFrames1 options (only values the driver returned):\n");
            auto opt = [&](const char* key, int rc, int v, const char* const* names, int n) {
                if (rc != 0) { std::printf("    %-22s not exposed (%s)\n", key, af_diag_adlx_result_name(rc)); return; }
                j.str(key, enum_name(names, n, v));
                std::printf("    %-22s %s\n", key, enum_name(names, n, v));
            };
            if (ext.algorithm_supported_rc == 0 && ext.algorithm_supported)
                opt("algorithm", ext.algorithm_rc, ext.algorithm, kAlgorithm, 3);
            else
                std::printf("    %-22s not supported\n", "algorithm");
            opt("search_mode", ext.search_mode_rc, ext.search_mode, kSearchMode, 3);
            opt("performance_mode", ext.performance_mode_rc, ext.performance_mode, kPerfMode, 3);
            opt("fast_motion_response", ext.fast_motion_response_rc, ext.fast_motion_response, kFastMotion, 2);
        } else {
            std::printf("  No optional AFMF parameters exposed (IADLX3DAMDFluidMotionFrames1 absent)\n");
        }
        j.end_obj();
        j.end_obj();
        std::printf("AFMF state: %s%s\n", state,
                    std::strcmp(state, "on_unconfirmed") == 0 ? "  (driver setting is on; actual frame generation is NOT confirmed)" : "");

        // ---- Metrics ----
        af_gpu_metrics m = {};
        af_result rm = af_get_gpu_metrics(selected, &m);
        j.begin_obj("metrics");
        j.str("result", af_result_string(rm));
        if (rm == AF_OK) {
            j.num("timestamp_ms", (long long)m.timestamp_ms);
            if (m.has_usage) j.num("usage_percent", m.usage_percent); else j.null("usage_percent");
            if (m.has_temperature) j.num("temperature_c", m.temperature_c); else j.null("temperature_c");
            if (m.has_power) j.num("gpu_power_w", m.power_w); else j.null("gpu_power_w");
            if (m.has_clock) j.num("clock_mhz", (long long)m.clock_mhz); else j.null("clock_mhz");
            std::printf("\nMetrics sample (GPU [%d], ts=%lld ms):\n", selected, (long long)m.timestamp_ms);
            if (m.has_usage) std::printf("  usage        %.1f %%\n", m.usage_percent); else std::printf("  usage        -\n");
            if (m.has_temperature) std::printf("  temperature  %.1f C\n", m.temperature_c); else std::printf("  temperature  -\n");
            if (m.has_power) std::printf("  GPU power    %.1f W (chip, not whole system)\n", m.power_w); else std::printf("  GPU power    -\n");
            if (m.has_clock) std::printf("  clock        %d MHz\n", m.clock_mhz); else std::printf("  clock        -\n");
        } else {
            j.str("error", last_error());
            std::printf("\nMetrics: %s %s\n", af_result_string(rm), last_error().c_str());
        }
        // FPS as the AMD driver counts it (AMD Software overlay). Only while a game runs full screen.
        int32_t fps = -1;
        af_result rf = af_get_current_fps(&fps);
        j.str("fps_result", af_result_string(rf));
        if (rf == AF_OK) {
            j.num("fps", (long long)fps);
            std::printf("  AMD FPS      %d (full-screen game, as counted by the AMD driver)\n", fps);
        } else {
            j.null("fps");
            std::printf("  AMD FPS      - (%s: no full-screen game or not reported)\n", af_result_string(rf));
        }
        j.end_obj();

        // ---- Toggle test ----
        if (!toggle) {
            j.null("toggle_test");
        } else {
            j.begin_obj("toggle_test");
            std::printf("\nToggle test (changes the driver setting, then restores it):\n");
            bool pass = false;
            std::string detail;
            if (!have_writer) {
                detail = "refusing to toggle: " + mutex_detail;
            } else if (std::strcmp(state, "unavailable") == 0) {
                detail = "AFMF unavailable; nothing toggled";
            } else if (file_exists(state_path)) {
                detail = "leftover state file " + state_path + " still present (see leftover restore above); refusing to toggle";
            } else {
                const int original = enabled;
                const int target = !original;
                SavedState s{original, target, selected, utc_now()};
                if (!write_state(state_path, s)) {
                    detail = "cannot write state file; refusing to toggle";
                } else {
                    j.num("original_enabled", (long long)original);
                    j.str("state_file", state_path);
                    std::printf("  saved original=%d to %s\n", original, state_path.c_str());

                    int after_set = -1, after_restore = -1;
                    af_result r1, r2, r3, r4;
                    {
                        std::lock_guard<std::mutex> lock(g_mx);
                        g_toggle_gpu = selected;
                        g_toggle_original = original;
                        g_toggle_active = true;
                        r1 = af_afmf_set_enabled(selected, target);
                    }
                    Sleep(500);
                    {
                        std::lock_guard<std::mutex> lock(g_mx);
                        r2 = af_afmf_is_enabled(selected, &after_set);
                    }
                    std::printf("  set %d: %s  re-read: %d (%s)\n", target, af_result_string(r1), after_set, af_result_string(r2));
                    {
                        std::lock_guard<std::mutex> lock(g_mx);
                        r3 = af_afmf_set_enabled(selected, original);
                    }
                    Sleep(500);
                    {
                        std::lock_guard<std::mutex> lock(g_mx);
                        r4 = af_afmf_is_enabled(selected, &after_restore);
                        if (r4 == AF_OK && after_restore == original) {
                            DeleteFileA(state_path.c_str());
                            g_toggle_active = false;
                        } else {
                            // Last attempt; keeps the state file on failure so the next run retries.
                            std::string d;
                            if (restore_original(selected, original, state_path, d)) {
                                g_toggle_active = false;
                                after_restore = original;
                            }
                        }
                    }
                    std::printf("  restore %d: %s  re-read: %d (%s)\n", original, af_result_string(r3), after_restore, af_result_string(r4));

                    const bool toggled = r1 == AF_OK && r2 == AF_OK && after_set == target;
                    const bool restored = !g_toggle_active;
                    pass = toggled && restored;
                    j.str("set_result", af_result_string(r1));
                    j.num("read_after_set", (long long)after_set);
                    j.str("restore_result", af_result_string(r3));
                    j.num("read_after_restore", (long long)after_restore);
                    j.boolean("toggled", toggled);
                    j.boolean("restored", restored);
                    detail = !restored ? "RESTORE FAILED: state file kept, next run retries"
                             : !toggled ? "setting did not change; restored"
                                        : "toggle and restore verified via ADLX read-back";
                    if (!toggled || !restored) detail += std::string(" (") + last_error() + ")";
                }
            }
            j.boolean("pass", pass);
            j.str("detail", detail);
            j.str("note", "Read-back confirms the driver setting only, not frame generation in a game. Check whether a running game needs restart.");
            j.end_obj();
            std::printf("  result: %s - %s\n", pass ? "PASS" : "FAIL", detail.c_str());
            if (!pass) exit_code = 1;
        }
        release_writer();
    }

    j.end_obj();
    j.out += '\n';
    {
        std::lock_guard<std::mutex> lock(g_mx);
        af_shutdown();
    }

    if (!json_path.empty()) {
        FILE* f = nullptr;
        if (fopen_s(&f, json_path.c_str(), "wb") == 0 && f) {
            std::fwrite(j.out.data(), 1, j.out.size(), f);
            std::fclose(f);
            std::printf("\nJSON report: %s\n", json_path.c_str());
        } else {
            std::fprintf(stderr, "Cannot write JSON report to %s\n", json_path.c_str());
            if (exit_code == 0) exit_code = 3;
        }
    }
    return exit_code;
}
