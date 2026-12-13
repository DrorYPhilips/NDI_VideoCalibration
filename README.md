# NDI Video Calibration

## Content

This repository contains Video Configuration Lite, a .NET 8 Windows app for calibrating
Magewell frame-grabber video, plus its test projects.

## User guide

A step-by-step, animated user guide (network setup, connecting the grabber, selecting the
NDI source and calibrating the video input) is in
[`VideoConfigurationLite/Help/UserGuide.html`](VideoConfigurationLite/Help/UserGuide.html).
It is copied next to the app and opens in the default browser from the app's **Help** button.

## Development

### Prerequisites

- .NET 8 SDK on Windows (x64).
- The NDI 6 SDK is not included in this repository (it has its own license). Install it from
  <https://ndi.video/for-developers/ndi-sdk/> and place or copy it so that
  `NDI 6 SDK\Bin\x64\Processing.NDI.Lib.x64.dll` exists next to the solution. The build
  works without it, but the app cannot show NDI video until the DLL is beside the executable.

### Video Configuration Lite

Build everything with `dotnet build .\VideoConfigurationLite.sln -c Release`, or run the app:

```powershell
dotnet run --project .\VideoConfigurationLite\VideoConfigurationLite.csproj -c Release
```

The build copies `Processing.NDI.Lib.x64.dll` and its license notice from
`NDI 6 SDK\Bin\x64` (see `Directory.Build.props`) beside the built executable.

It connects to a Magewell device using the `Admin` account, reads brightness and contrast,
and applies changes directly to the grabber after confirmation. It does not change the
grabber password or save credentials. Communication uses the grabber's HTTP/MD5 protocol;
use only on an isolated trusted network.

To view live video, enter the NDI group (default `IntraSight`), select **Find NDI sources**,
choose the source belonging to the connected grabber, and select **Start video**. Click
the image (not the graph) to measure a pixel; a yellow cross marks the selection. The
histogram shows the distribution of raw pixel values and updates with the video. Lite
extracts Y from UYVY frames and applies a +1 display correction to pixel values 129–254;
it displays both the corrected value
and raw Y. Other NDI pixel formats are rejected rather than measured incorrectly. Video
source selection is separate from the control connection; verify they refer to the same
grabber. When closing, the app stops NDI discovery and video before exiting. The dark
calibration layout includes a histogram of raw Y values. With
**Apply changes live** (default) slider and spin-box changes are written to the grabber
after a short pause; Revert restores the values read at connect or **Read settings**.
Untick it to use **Apply to grabber** with confirmation instead. **Pick black point** and
**Pick white point** mark pixels on the live image; **Manual calibration** then searches
brightness until the black point reads 0 and contrast until the white point reads 255
(repeating up to 5 rounds), and can be cancelled. **Auto calibration** selects the
points automatically before running the same adjustment. It is unverified on real hardware and
changes grabber settings. Lite does
not implement a Save/Cancel workflow or audit logging, and is not validated for clinical use.

For a no-installer, self-contained Windows x64 folder (the runtime packs must be available):

```powershell
dotnet publish .\VideoConfigurationLite\VideoConfigurationLite.csproj -c Release -r win-x64 --self-contained true -o .\VideoConfigurationLite\bin\lite-live
```

The published folder includes `Processing.NDI.Lib.x64.dll` and the NDI license notice from
the NDI 6 SDK. Run `VideoConfigurationLite\bin\lite-live\VideoConfigurationLite.exe`.
Copy the entire `lite-live` folder to another Windows x64 computer; no .NET installation
is required there. NDI is subject to its own licensing and redistribution terms.


## NDI SDK

The NDI 6 SDK is not included in this repository (licensed software). Install it from <https://ndi.video/for-developers/ndi-sdk/> and copy its `Bin`, `Include` and `Lib` folders into a `NDI 6 SDK` folder at the repository root; the build then copies `Processing.NDI.Lib.x64.dll` beside the app.
