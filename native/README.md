# AllyFlow.Native and allyflow-diag

`AllyFlow.Native.dll` implements the C API in `include/allyflow_native.h` over AMD ADLX.
It loads `amdadlx64.dll` (installed with the AMD driver) at runtime, so it also loads on
machines without an AMD driver; `af_init` then returns `AF_ERR_ADLX_UNAVAILABLE`.
Both binaries use the static CRT and need no VC++ redistributable.

`allyflow-diag.exe` is a console report tool built on the DLL. It also uses a few extra
diagnostic exports declared in `src/allyflow_diag_ext.h`; those are not part of the shared contract.

`af_afmf_get_tuning` and `af_afmf_set_tuning` read and write the AFMF 2.1 options of
`IADLX3DAMDFluidMotionFrames1` (search mode, performance mode, fast motion response, and the
algorithm on drivers that offer it). A field the driver does not report reads as -1, and a field
set to -1 is left unchanged. The app uses them for its «Настроить AFMF для 25–30 к/с» button and
never writes the algorithm; `allyflow-diag` only reads the options.

## Build

Requirements: Visual Studio with the x64 C++ toolset (VS 18 Insiders works, including its
bundled CMake and Ninja), Windows SDK, and git.

```powershell
cd native
.\build.ps1            # fetches ADLX (pinned tag v2.0) if needed, builds Release x64
.\build.ps1 -Clean     # rebuild from scratch
.\build.ps1 -VsPath "C:\Program Files\Microsoft Visual Studio\18\Insiders"
```

`fetch-adlx.ps1` shallow-clones the ADLX SDK at a pinned tag into `third_party/ADLX`
(gitignored, about 21 MB). Outputs land in `out/bin/`:
`AllyFlow.Native.dll`, `allyflow-diag.exe`. The import library is in `out/lib/`.

## Run on the ROG Xbox Ally X

Copy `out\bin\allyflow-diag.exe` and `out\bin\AllyFlow.Native.dll` into one folder on the device.

```powershell
.\allyflow-diag.exe --json report.json            # read-only, safe
.\allyflow-diag.exe --toggle-test --json toggle.json
```

- Default mode only reads: adapters, versions, exposed ADLX interfaces, AFMF support and
  state, optional AFMF parameters, one metrics sample.
- `--toggle-test` **changes the real AMD driver setting**. It writes the original and the
  applied value to `%LOCALAPPDATA%\AllyFlow\diag-afmf-restore.txt` first (temp file, flushed
  to disk, then renamed over the target, so the file is either complete or absent), flips
  AFMF, re-reads, restores, re-reads, and prints PASS/FAIL. Ctrl+C or closing the console
  restores the original value. Override the path with `--state-file <file>`.
- If the process is killed anyway, the next run of the tool (any mode) handles the leftover
  file before anything else, following PLAN stage 3:
  - current value equals the saved applied value: restore the original, verify, delete the file;
  - current value differs: the user changed the setting since, so nothing is written, the file
    is deleted, and the tool reports `user changed setting, restore skipped`;
  - file empty or corrupt: nothing is written and the file is kept. Check AFMF in AMD Software >
    Gaming > Graphics, set it as you want, delete the file, and rerun. The toggle test refuses
    to run while the file exists.
- The leftover restore and the whole toggle test hold the named mutex
  `Local\AllyFlow.AfmfWriter`, which the AllyFlow app also holds during a game session. If
  another process holds it, the tool keeps any leftover file and refuses to toggle, with a
  message saying so. Read-only runs without a leftover file never take the mutex.
- `--gpu <index>` picks an ADLX GPU index; by default the first integrated AMD GPU is used.
- Close games before the toggle test. Whether a running game picks up the change without a
  restart has to be checked by hand in the game.

Exit codes: 0 OK (including a leftover skipped because the user changed the setting),
1 toggle test failed or refused, or leftover file not resolved (corrupt, lock busy, restore
failed), 2 ADLX unavailable, 3 JSON file not writable, 64 bad arguments.

## JSON report fields

| Field | Meaning |
|---|---|
| `tool_version`, `timestamp_utc`, `mode`, `os_version` | Run metadata. `mode` is `read-only` or `toggle-test`. |
| `adlx.init_result` | `af_init` result (`AF_OK`, `AF_ERR_ADLX_UNAVAILABLE`, `AF_ERR_NO_AMD_GPU`, ...). |
| `adlx.sdk_version` | ADLX SDK headers the DLL was built with. |
| `adlx.runtime_version` | ADLX version of the installed driver (`amdadlx64.dll`). Can be older than the SDK. |
| `adlx.error` | Detail when init failed. |
| `gpus[]` | AMD GPUs in ADLX order: `index` (the `gpu_index` used by the API), `name`, `vendor_id`, `device_id`, `driver_version`, `adrenalin_version` (empty if the driver lacks `IADLXGPU2`), `unique_id`, `is_integrated`, `vram_mb`. ADLX lists only AMD GPUs. |
| `selected_gpu_index`, `selection_reason` | GPU used for AFMF and metrics. |
| `leftover_restore` | `null`, or the handling of a file left over by an interrupted toggle test: `original_enabled`, `applied_enabled`, `created_utc`, `corrupt`, `action` (`restored`, `skipped_user_changed`, or `kept`), `ok`, `detail`. |
| `interfaces` | ADLX interface versions the installed driver exposes (`true`/`false`). `IADLX3DAMDFluidMotionFrames1` is required for the optional AFMF 2 parameters. |
| `afmf.scope` | The ADLX AFMF API takes no GPU or application, so the setting is treated as global. |
| `afmf.is_supported`, `afmf.is_enabled` | Raw ADLX values; `null` when the call failed or was skipped (`*_result` gives the reason). |
| `afmf.state` | `unavailable` (no ADLX, no AMD GPU, or driver reports AFMF unsupported), `off`, or `on_unconfirmed` (driver setting is on; ADLX cannot confirm that frames are actually generated in a game). The tool never reports "working". |
| `afmf.afmf1_interface`, `afmf.options` | Optional AFMF parameters, present only if the driver exposes `IADLX3DAMDFluidMotionFrames1` and the getter succeeded: `algorithm` (auto/enhanced/standard), `search_mode` (auto/standard/high), `performance_mode` (auto/quality/performance), `fast_motion_response` (repeat_frames/blended_frames). |
| `metrics` | One `IADLXPerformanceMonitoringServices` sample: `usage_percent`, `temperature_c`, `gpu_power_w` (GPU/chip power as reported by ADLX, not whole-system), `clock_mhz`, `timestamp_ms`. `null` = metric not supported. `fps` is the frame rate of the full-screen game as counted by the AMD driver (`GetCurrentFPS`, the AMD Software overlay metric), `null` with `fps_result` = `AF_ERR_NOT_SUPPORTED` when no game runs full screen. Run the tool while the game is in front to see it. |
| `toggle_test` | `null` in read-only mode. Otherwise `original_enabled`, `set_result`, `read_after_set`, `restore_result`, `read_after_restore`, `toggled`, `restored`, `pass`, `detail`. A pass confirms only the driver setting read-back. |
