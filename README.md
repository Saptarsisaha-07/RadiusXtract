# RadiusXtract

> **Automated, GPU-accelerated AI + RANSAC 3D point cloud cylinder fitting and pipe radius estimation for industrial LiDAR scans.**

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue)](https://www.microsoft.com/windows)
[![Framework](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![UI](https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D7)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![AI](https://img.shields.io/badge/AI-PointNet%2B%2B%20ONNX-3dc7eb)](https://onnxruntime.ai/)
[![Graphics](https://img.shields.io/badge/Viewport-Direct3D%20%2F%20WebGL%202.0-brightgreen)](https://developer.mozilla.org/en-US/docs/Web/API/WebGL_API)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**Author:** [Saptarsi Saha](https://github.com/Saptarsisaha-07)

---

## Overview

**RadiusXtract** is a Windows 10/11 desktop application built with WinUI 3, ONNX Runtime, and hardware-accelerated WebGL 2.0 (`WebView2`) for inspecting 3D LiDAR and laser scans of cylindrical industrial pipes (`20 mm` – `380 mm` nominal radius). It segments pipe surfaces from structural clutter using **PointNet++** (`Assets/Models/pointnet2_ssg.onnx`) and fits exact cylindrical geometry using **PCA**, **Taubin algebraic circle fitting**, and **RANSAC consensus** — reporting outer radius, diameter, length, axis orientation vector, inclination angle, RMS residual error, and fit confidence in real time.

---

## Features

### 1. AI Segmentation & Single-Pipe Cylinder Fitting
- **PointNet++ ONNX Inference (`DeepSegEngine`):** Automatically partitions spatial cells and classifies points into **Pipe Surface** vs. **Background / Structural Clutter**.
- **PCA + Taubin + RANSAC Pipeline (`CylinderFitter.Fit`):** Estimates candidate pipe axes via local surface normals and PCA covariance, performs unbiased Taubin algebraic 2D circle fitting, and refines inliers with an `8 mm` physical tolerance (`MinPipeRadius = 20 mm`, `MaxPipeRadius = 380 mm`).
- **Broad Format Ingestion:** Opens native `.pcd` (ASCII & Binary v0.7) files directly, and converts `.laz`, `.las`, `.ply`, `.xyz`, `.pts`, `.txt`, and `.e57` scans automatically using the bundled `Tools/lidar_to_pcd.exe` sidecar (`float64` origin-shifting to prevent millimeter rounding jitter on georeferenced scans).

### 2. High-DPI Hardware-Accelerated 3D Viewport
- **Native Per-Monitor V2 HD Crispness:** Declared in `app.manifest` (`PerMonitorV2`) with dynamic `devicePixelRatio` canvas & 3D point scaling across high-DPI displays.
- **Color Modes:** Switch between **AI Seg** (default on load), **Axis (XYZ)**, **Depth**, and **Solid** colormaps.
- **Visual Overlays & Smart Control Guards:**
  - **Fitted cylinder:** Bright gold parametric cylinder wireframe rendered clearly alongside surface points (`Off` by default on each loaded scan until estimated).
  - **Show outliers:** Highlights AI clutter points and points outside the `8 mm` cylinder fit tolerance in red.
  - **Reference grid** & **3D Axis Gizmo (`X`/`Y`/`Z`):** Toggleable CAD reference ground grid and live-rotating bottom-left orientation gizmo.
  - **Auto-orbit** & **Point Size (`1 px` – `16 px`):** Gentle automatic rotation (pauses while dragging) and adjustable disc size.
  - **Reset View vs. Fit to View:** `Reset View` restores default camera angle and framing; `Fit to View` re-centers and zooms while preserving your current viewing angle.
  - **Drag & Drop:** Drop any supported point cloud scan straight into the Home viewport.

### 3. Batch Processing, History, Console & Reporting
- **Batch Processing (`Batch`):** Queue multiple point clouds at once, choose **Parallel** or **Sequential** execution mode, monitor live queued/in-progress/completed/failed counters, and click **Inspect** on any finished item to load its scan directly into the 3D Home viewer.
- **Persistent Measurement History (`History`):** Automatically records real single-file and batch runs across sessions (`%LocalAppData%\RadiusXtract`), supports **Clear**, and exports formatted `.csv` logs.
- **Workspace Back / Forward Navigation & Clear:** Persistent title-bar Back/Forward history (`Alt+Left` / `Alt+Right` or Mouse `X1` / `X2`) restores loaded workspaces and settings; **Clear** resets Home, Batch, or History cleanly.
- **Draggable Console Overlay:** Displays real loaded filename, point count, AI segmentation counts, inlier percentage, RMS error, and estimated radius.
- **Dynamic Fit Badges:** Confidence badge (**Good fit**, **Moderate fit**, **Low confidence**) and progress bar reflect real computed fit quality dynamically.
- **Smart Report Exporting:** Copies formatted inspection reports to clipboard or opens Windows **Save As** pre-filled with `RadiusXtract_Report_<file_name>.txt`, automatically appending ` (1)`, ` (2)`, etc. when a file already exists in the chosen folder.

### 4. Synchronized Units & Persistent Controls Settings
- **Live Unit Switching (`mm` / `m` / `in`):** Synchronized seamlessly across Home, Batch, History, Status Bar, and Settings.
- **Viewport Defaults:** Persisted toggles for **Auto-orbit**, **Show axis gizmo**, and **Load full density** (up to `500,000` points vs. `25,000`-point downsampling; toggling updates an already-open scan immediately).
- **Customizable 3D Controls:** Configure **Mouse orbit & pan mapping** (`Left: Orbit / Right: Pan` or `Left: Pan / Right: Orbit`), **Middle button drag** (`Pan`, `Orbit`, or `Disabled`), and **Invert scroll zoom**, saved automatically across restarts.

---

## System Prerequisites

1. **Operating System:** Windows 10 (version 19041+) or Windows 11 (`x64`).
2. **.NET SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (required only for building from source; standalone published builds are self-contained).
3. **WebView2 Runtime:** Built into Windows 10/11 (or install from [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)).
4. **Graphics Card:** Direct3D 11 / WebGL 2.0 compatible GPU recommended for smooth 3D viewport rendering.

---

## How to Build & Run

### Method 1: Visual Studio 2022 / 2026 (Recommended for Developers)

1. Clone the repository or click **Code → Download ZIP** and extract it:
   ```powershell
   git clone https://github.com/Saptarsisaha-07/RadiusXtract.git
   ```
2. Open `RadiusXtract.sln` in Visual Studio (with the **.NET desktop development** and **Windows App SDK** components installed).
3. Set Configuration to **`Debug`** or **`Release`** and Platform to **`x64`**.
4. Press **`F5`** to build and launch.

---

### Method 2: .NET CLI (PowerShell / Terminal)

If `.NET 10` is installed in the standard system path or user-local `%LocalAppData%\Microsoft\dotnet`, run from the project root containing `RadiusXtract.csproj`:

```powershell
# Optional if dotnet is installed per-user in AppData:
$env:DOTNET_ROOT = "$env:LocalAppData\Microsoft\dotnet"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

dotnet build RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64
dotnet run --project RadiusXtract.csproj -c Release -p:Platform=x64
```

---

### Method 3: Standalone Self-Contained Unpackaged Build (`publish\RadiusXtract.exe`)

This produces a portable folder (`publish\`) that runs directly by double-clicking `RadiusXtract.exe` on any Windows x64 PC. Because this project uses **unpackaged WinUI 3** (`<WindowsPackageType>None</WindowsPackageType>`), make sure compiled `*.xbf` XAML resources (`App.xbf`, `MainWindow.xbf`, and `Views\*.xbf`) are copied into `publish\` after publishing:

```powershell
$env:DOTNET_ROOT = "$env:LocalAppData\Microsoft\dotnet"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

# 1. Build & self-contained publish for win-x64
dotnet build RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64
dotnet publish RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64 -o publish --self-contained true --no-build

# 2. Copy compiled XAML (.xbf) files into publish\ for unpackaged WinUI 3 execution
$binDir = "bin\x64\Release\net10.0-windows10.0.19041.0\win-x64"
Get-ChildItem $binDir -Filter *.xbf -Recurse | ForEach-Object {
    $rel = $_.FullName.Substring((Resolve-Path $binDir).Path.Length + 1)
    $dest = Join-Path "publish" $rel
    New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
    Copy-Item $_.FullName $dest -Force
}

# 3. Launch the standalone executable
Start-Process ".\publish\RadiusXtract.exe"
```

*(Note: Stop any already-running `RadiusXtract.exe` instance before rebuilding or republishing into `publish\`.)*

---

## Verification Dataset (`VerificationData/`)

The `VerificationData/` folder contains synthetic and real LiDAR pipe scans along with `*_ground_truth.csv` reference tables used to verify measurement accuracy against known diameters:

| File | Description |
| :--- | :--- |
| `01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles.pcd` | Half-cut single pipe (`R = 43.7 mm`, `L = 1.1 m`) + ground-truth CSV |
| `02_single_pipe_R27.3mm_D54.6mm_with_wall_floor_table_box_sphere.pcd` | Single pipe (`R = 27.3 mm`) with walls, floor, table, box, sphere + CSV |
| `03_5pipes_...pcd` – `06_15pipes_...pcd` | Multi-pipe benchmark scenes (`18.6`–`124.2 mm`) with and without clutter + CSVs |
| `07_single_pipe_R61.8mm_D123.6mm_with_wall_only.pcd` | Single pipe (`R = 61.8 mm`) next to vertical wall plane + CSV |
| `pipe_single_R50mm.pcd`, `test_sample.pcd` | Clean single-pipe verification samples (`R = 50 mm`, `R = 150 mm`) |
| `real_pipe1_groundtruth_208mm.laz`, `real_pipe4_..._108mm.laz`, `real_pipe6_..._256mm.laz`, `real_plant_scene_pipe4_with_walls.laz` | Real compressed `.laz` LiDAR pipe scans and plant scene with walls |

---

## Project Architecture

```text
RadiusXtract/
├── RadiusXtract.sln                 # Visual Studio solution
├── RadiusXtract.csproj              # .NET 10 / WinUI 3 / ONNX Runtime config
├── app.manifest                       # PerMonitorV2 DPI awareness manifest
├── Assets/
│   ├── Models/
│   │   ├── pointnet2_ssg.onnx         # Pre-trained PointNet++ SSG ONNX segmentation model
│   │   └── pointnet2_ssg.onnx.json    # Model metadata & normalization parameters
│   └── pointcloud_viewer.html         # Hardware-accelerated WebGL 2.0 3D renderer & gizmo
├── Helpers/
│   ├── CylinderFitter.cs              # PCA axis discovery, Taubin circle fit & RANSAC peeling
│   ├── DeepSegEngine.cs               # Multi-threaded ONNX PointNet++ spatial-cell inference
│   ├── PcdReader.cs                   # Buffered ASCII / Binary PCD v0.7 parser
│   ├── PointCloudRenderer.cs          # Software rasterizer fallback
│   ├── SaveFileDialogHelper.cs        # Windows Save As dialog with automatic conflict numbering
│   ├── StubData.cs                    # Default state helpers
│   └── UnitConverter.cs               # Live mm / m / in conversion & formatting
├── Models/
│   ├── BatchFileItem.cs               # Batch queue item model
│   ├── HistoryItem.cs                 # Persisted history run record
│   ├── HomeWorkspaceSnapshot.cs       # Back/Forward workspace state snapshot
│   └── PipeResult.cs                  # Single-pipe geometric & fit quality model
├── Services/
│   └── LidarConversionService.cs      # Async raw LiDAR (.laz/.las/.ply/.xyz/.e57) converter bridge
├── Styles/
│   ├── Colors.xaml                    # Dark industrial theme palette
│   └── Controls.xaml                  # Reusable WinUI card/button/input styles
├── Tools/
│   ├── lidar_to_pcd.exe               # Standalone Windows LiDAR-to-PCD converter sidecar
│   ├── lidar_to_pcd.py                # Python reference LiDAR converter script
│   ├── requirements.txt               # Python converter dependencies (laspy[lazrs], numpy, plyfile)
│   └── sample_pipe.laz                # Quick sample .laz pipe scan
├── VerificationData/                  # Single/multi-pipe .pcd & .laz verification files + CSVs
├── ViewModels/
│   ├── AppShellViewModel.cs           # Navigation & global unit synchronization
│   ├── BatchViewModel.cs              # Batch queue & stats state
│   ├── EstimateViewModel.cs           # Home telemetry & viewport control bindings
│   ├── HistoryViewModel.cs            # Persistent JSON history store & CSV export
│   └── SettingsViewModel.cs           # Persisted viewport defaults, units & 3D mouse controls
├── Views/
│   ├── BatchPage.xaml(.cs)            # Parallel / Sequential batch processing UI
│   ├── EstimatePage.xaml(.cs)         # Primary 3D inspection view & WebView2 bridge
│   ├── HistoryPage.xaml(.cs)          # Measurement history log UI
│   └── SettingsPage.xaml(.cs)         # Two-column settings & 3D controls UI
├── MainWindow.xaml(.cs)               # Title bar, Back/Forward navigation & floating Console
├── LICENSE                            # MIT License (Copyright (c) 2026 Saptarsi Saha)
└── README.md                          # Project documentation
```

---

## License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.
