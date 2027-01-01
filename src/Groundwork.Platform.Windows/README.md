# Windows platform host

WP01-L1 provides one Win32 top-level window. The composition root constructs a `WindowsHostModule` with `WindowsHostOptions`, the runtime's `UiWake` and its `RuntimeOwnership`. It initializes the module with the accepted `EngineModuleContext` and awaits `StartAsync` before enabling simulation. The module implements `IInputSource` and `IHostWindowStateSource`, so consumers use Core types only.

The width and height options set initial outer-window dimensions in pixels. `HostWindowSnapshot` reports the current client area. Its revision advances when size, focus or phase changes. The game chooses the DPI awareness of its process. In a per-monitor aware process both are physical pixels, and the window takes the bounds that Windows suggests when it moves to a monitor with another scale. Minimized dimensions are zero. Close requests latch terminal runtime stop and prevent reopening. The host accepts one initialization and startup, then stops and disposes idempotently.

The module owns one STA thread, native window, and registered class. The borrowed UI wake belongs exclusively to the window pump and signals terminal intent. The thread waits in `MsgWaitForMultipleObjectsEx` when idle and handles at most 64 messages before testing the wake again. It destroys the window and unregisters the class on its owner thread. Ownership stays registered until native cleanup and borrowed wake access end. If native release fails, the runtime retains custody and `Failure` exposes the primary and cleanup errors separately.

The input producer runs only on the window thread. The simulation consumer captures an immutable snapshot of the retained transitions and current held controls. Keyboard repeat does not add another press. Mouse button capture follows held buttons and capture loss releases them. Focus loss and close clear held controls and pointer position. A full transition buffer drops further transitions until capture and reports the gap while still updating authoritative held state. Event sequences are strictly increasing within a host, including dropped transitions.

The stop wait uses Core's settlement deadline and the caller's wait token. Core bounds teardown using its last trusted clock sample and system watchdog without invoking the injected clock during the wait. An expired deadline reports incomplete cleanup while the owner continues teardown. This keeps the runtime from releasing the window or its wake early.

## Text input and cursor

The module implements `IHostInputModes`. A host that never calls it sees no difference.

`SetTextInput(true)` reports what the player types with the active keyboard layout as `CharacterTyped` events. Windows composes dead keys and the host joins surrogate pairs. Enter, Backspace, the arrows and Ctrl combinations stay key events, which do not repeat. A text field repeats them itself while `HeldControls` contains the key. A key that is already held when text input starts, or when the focus returns, types nothing until its next press. Turn text input on only while a field is open. Otherwise held keys fill the transition buffer with characters.

`SetCursorMode` selects one of three modes:

| Mode | Cursor | Mouse reports |
| --- | --- | --- |
| `Free` | visible | position |
| `Hidden` | invisible over the client area | position |
| `Captured` | invisible, stands still | relative movement in `PointerMotion` |

`Captured` holds the cursor where it is, so neither the view nor the cursor jumps when a menu opens or closes. Only a cursor outside the client area moves to its edge, because a click there would leave the window. The movement comes from raw input. It has no pointer acceleration and does not depend on the display scale. Remote desktops and virtual machines report places instead, and the host turns them into movement. `SetCursorPos` moves no captured view, so automated input has to send relative mouse movement.

Focus loss, minimize, close, the window menu and a press on the window frame free the cursor at once. The requested mode returns on its own when the window is open and focused again. Windows can drop the hold, for example when another program sets its own. The next mouse move restores it. If Windows refuses raw input or the cursor position, the cursor stays free and each mouse move tries again.

## Presentation target

After startup, a Windows renderer can acquire the exclusive target using
`TryAcquirePresentationTarget`. Read its coherent window snapshot and wait
for revisions separately from the host's terminal UI wake. Each native
operation needs a scoped admission from the target. Use its HWND only during
that operation. The renderer retains its own runtime ownership until GPU work
and device cleanup are settled.

Close revokes admission and leaves the STA dispatching messages while the
provider settles already-admitted work. Dispose the target lease only after
releasing swap-chain references. The STA destroys its window after the lease
acknowledgment and all admitted operations end. At the runtime deadline the
host reports incomplete cleanup while it retains the live target. Hosts
without a presentation lease follow the normal Win32 shutdown path. See the
[WP02 contract](../../docs/architecture/wp02-d3d12-renderer-contract.md).

## Verification

Run the lane's locked project restore and normal tests on Windows. Run the smoke category separately on an unlocked interactive desktop. The smoke owns a uniquely named window and checks resize, focus loss and reacquisition, minimize/restore, native close, class unregistration, and retained-wake shutdown while idle. The handle-count delta is recorded as an observation because the runner can allocate unrelated handles.

```powershell
$project = 'tests/Groundwork.Platform.Windows.Tests/Groundwork.Platform.Windows.Tests.csproj'
dotnet restore $project --configfile NuGet.Config --locked-mode
dotnet test $project -c Release --no-restore --filter 'TestCategory!=WindowsDesktopSmoke'
dotnet test $project -c Release --no-build --no-restore --filter 'TestCategory=WindowsDesktopSmoke'
```

## Windows audio output

`WindowsAudioOutput` owns one background STA and the sole `SpatialAudioMixer.Render`
consumer. Construct it during host startup and dispose it during shutdown, outside
simulation callbacks. The game remains the single command producer. Output failures
are exposed by `State` and `LastError`; they never wait for the world loop. While an
endpoint is unavailable, the output owner advances a preallocated discard buffer so
old one-shot events do not accumulate for reconnect.

The narrow backend uses WASAPI shared/event mode with stereo float client samples
and engine format conversion. Endpoint buffer size and padding control writes;
256-frame offline blocks do not prescribe device latency. Oversized endpoint buffers
(above 16,384 frames) are refused. Endpoint COM interfaces, packets and event handles
stay on their owning thread through disconnect/reopen and shutdown. Mute is a queued
mixer command and does not change Windows volume.

WASAPI was selected for the Windows-only scope without an additional native library
or resource-manager/job layer. See Microsoft's [shared-mode initialization](https://learn.microsoft.com/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize)
and [render buffer protocol](https://learn.microsoft.com/windows/win32/coreaudio/rendering-a-stream).
Fake-device lifecycle tests cover unavailable output, disconnect/reopen, producer
queue recovery and owner-thread shutdown. Actual device behavior, callback latency
and playable WYU integration remain unqualified until native acceptance is available.

While a device session is open, the output thread registers with MMCSS as "Pro Audio"
and reverts on disconnect and shutdown. Opening an endpoint and advancing the
unavailable timeline stay at ordinary priority. If the registration is refused,
output continues at ordinary priority and `Timing.MultimediaPriority` is false.

`Timing` describes the latest opened device session and is null until the output
thread has stopped. It reports fill duration and wake intervals at one-microsecond
resolution next to the endpoint period, without locks or allocation in the callback.
`EmptyBufferWakes` counts wakes that found no queued frames, an upper bound for
underruns. The proposed target compares `FillP99` with half of `PeriodMicroseconds`.
Wake intervals show late scheduling, which fill duration cannot.

With a default endpoint, compare ordinary and MMCSS priority under CPU load:

```powershell
dotnet test tests/Groundwork.Platform.Windows.Tests -c Release --filter 'FullyQualifiedName~AudioDeviceSmoke' --logger 'console;verbosity=detailed'
```

Packet fault fixtures measure zero warmed managed allocations and balanced release
for device HRESULT failures, invalid padding and null packets. These errors return
raw status values; device setup/recovery happens outside the periodic packet path.
Actual driver and OS behavior still requires native acceptance.
