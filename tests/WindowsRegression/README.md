# Windows performance regression checks

Requires Windows, an interactive desktop, and the .NET 10 SDK. Do not run alongside another launcher/pet instance or hold movement keys during a run. The tests create temporary WPF windows and do not load or save pet settings.

From the repository root:

```powershell
dotnet run --project tests/WindowsRegression -c Release
```

The executable exits nonzero on failure. It checks immediate popover interaction, interrupted animations, unload/reload subscription cleanup, pet mouse gestures, simulated movement/release in software and GPU modes, and the existing physics self-test.

Mouse checks raise routed events on the real WPF pet root, including double-click counts,
drag threshold crossing, normal release and capture loss. Mouse gestures must not toggle
manual sneak, and explicit menu/Shift crouching must remain intact. The test offsets the
recorded press position to trigger a drag without moving the user's cursor.

Settings ownership, topmost synchronization, and save/cancel tests are outside its scope.
Avalonia mouse bindings are not exercised by this WPF suite.

GPU texture checks cover transparent, translucent, and opaque overlays on classic and
slim skins, with jointed and subdivided meshes. They check bilinear samples along face
edges for atlas bleed, verify continuous UVs between adjacent strips, and ensure that the
overlay atlas contains no base-layer pixels. Empty overlay faces must be absent from the
GPU mesh, while even a single texel with alpha 1 must survive. Rendered comparisons cover
three sizes and combinations of head pitch/yaw, including looking down and to the right.
Run just these checks without opening test windows:

```powershell
dotnet run --project tests/WindowsRegression -c Release -- --pet-texture-only
```

Instance icon checks cover which on-disk file counts as the icon (`icon.png`, the HMCL
convention, first; then PCL's `PCL\Logo.png`), that resetting an icon never deletes PCL's
file, and that a PCL logo replaced after a reset shows up again. Run just these without
opening test windows:

```powershell
dotnet run --project tests/WindowsRegression -c Release -- --icons-only
```

Loader-catalog checks drive `LoaderCatalog` through a fake HTTP handler (no network, sandboxed
cache folder): the first refresh fetches every endpoint once and writes one cache file per loader
kind, later refreshes send only conditional requests and get 304s, a restart restores the catalog
from disk without any request, an upstream change is picked up, and an outage keeps the stale data
while reporting "not ready" instead of "no builds". Run just these:

```powershell
dotnet run --project tests/WindowsRegression -c Release -- --catalog-only
```

The movement checks are not keyboard-to-display latency measurements. Check fast real A/D + Space input, animated popover clicks, and multi-monitor DPI transitions before merging the performance PR.

Button checks use the real theme template and assert a stable hit area, continuous
press/release poses, and clock cleanup. They also assert that an idle button becoming
visible starts no animation at all — the template's motion behavior must not spin
no-op tweens for every button on screen. Page checks cover repeated visibility changes,
nested transitions, unload/reload, and restoration of existing opacity and bitmap caches.
Popover-motion checks cover short upward/downward slides without scaling or overshoot,
fade direction, interrupted reopening, and clock/cache cleanup.
Popover checks include interrupted closing, temporary cache cleanup, and pinned alignment.
Page-direction checks cover the shared ordering rule the WPF and Avalonia shells both
read: moving down the sidebar slides a page in from above, moving back up slides it in
from below, the home page only fades in, and the instance config page sits one level
below the instance list.

For a visible-window frame-pacing report, build the WPF app in Release and run:

```powershell
src/NegiCraftLauncher.App/bin/Release/net10.0-windows/NegiCraftLauncher.exe --ui-performance --report bin/ui-performance/after.json
```

Run it separately from the regression suite. The probe reports unique WPF rendering
callbacks and input dispatcher delays at the actual window size and DPI; it is not
an independent measurement of displayed FPS. Optional `--no-effects` and
`--no-static-cache` switches are diagnostic comparisons only.
