# RadiusXtract

> **Identify pipe clusters and estimate their radius from industrial 3D point clouds using PointNet++ segmentation, geometric clustering, and RANSAC cylinder fitting.**

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue)](https://www.microsoft.com/windows)
[![Framework](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![UI](https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D7)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![AI](https://img.shields.io/badge/AI-PointNet%2B%2B%20ONNX-3dc7eb)](https://onnxruntime.ai/)
[![Graphics](https://img.shields.io/badge/Viewport-Direct3D%20%2F%20WebGL%202.0-brightgreen)](https://developer.mozilla.org/en-US/docs/Web/API/WebGL_API)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**Author:** [Saptarsi Saha](https://github.com/Saptarsisaha-07) · **User Manual:** [RadiusXtract_User_Manual.pdf](RadiusXtract_User_Manual.pdf)

---

## Overview

**RadiusXtract** (`v4.2.1`) is a Windows desktop application built with **WinUI 3**, **ONNX Runtime**, and a **WebGL 2** viewport hosted in WebView2 for automated pipe identification and metrology from 3D LiDAR and laser point clouds.

The system solves two coupled industrial inspection challenges in one pipeline:
1. **Multi-pipe segregation in cluttered scenes** — separating individual pipes from walls, floors, tables, boxes, and neighboring pipes into selectable 3D clusters.
2. **Accurate parametric cylinder measurement** — estimating outer radius, diameter, observed length, 3D axis, inclination, RMS residual, and fit confidence for pipes from `15` to `380 mm` in radius (rejecting degenerate scans that do not form a valid cylinder).

---

## Hybrid Pipeline & Why These Stages Work Together

RadiusXtract combines **Deep Learning (PointNet++)**, **Geometric Multi-Pipe Segregation**, and **Normal-Aligned RANSAC** into a four-stage pipeline so each stage compensates for the limitations of the others:

```text
Raw LiDAR / PCD ──▶ [1. float64 Origin-Shifted Ingestion]
                           │
                           ▼
                    [2. PointNet++ ONNX Segmentation]  (binary pipe vs. clutter mask)
                           │
                           ▼
                    [3. Multi-Pipe Clustering & Residual Recovery]
                        • AI-candidate 3D voxel clustering & plane stripping
                        • Residual geometric recovery for partial / occluded pipes
                        • Bounded iterative RANSAC peeling & collinear merging
                           │
                           ▼
                    [4. Normal-Aligned Multi-Scale RANSAC + Circle Fit]
                        • Dense voxel back-projection (up to 500k pts)
                        • Radius (15–380 mm), axis, extent, RMS & confidence
```

1. **Precision-Preserving Ingestion (`LidarConversionService` + `PcdReader`):** Raw `.laz`, `.las`, `.ply`, `.xyz`, `.pts`, and `.e57` scans are converted into origin-shifted binary `.pcd` files by subtracting the centroid in `float64` before `float32` serialization (`Tools/lidar_to_pcd.exe`), preventing millimeter rounding jitter on georeferenced coordinates. Native `.pcd` files (ASCII, binary, and LZF `binary_compressed`) load directly.
2. **Semantic Pipe Candidate Filtering (`DeepSegEngine` + `pointnet2_ssg.onnx`):** PointNet++ partitions the point cloud into `0.5 m` spatial cells, normalizes `[1, 2048, 3]` chunks, and predicts per-point pipe vs. background labels via ONNX Runtime.
3. **Multi-Pipe Geometric Segregation & Residual Recovery (`PipeSplitter`):**
   - **Instance separation:** PointNet++ outputs binary `pipe` vs. `background` labels rather than separate pipe IDs. `PipeSplitter` turns those candidates into discrete selectable pipes using 26-neighbor 3D voxel connectivity (`25 mm` grid), iterative planar obstacle stripping (`15 mm` tolerance), and bounded RANSAC peeling for touching or crossing pipes.
   - **Cross-sectional validation:** Candidate clusters must pass 2D cross-sectional roundness (`eigMin / eigMax ≥ 0.06`) and angular arc coverage (`≥ 25%`) checks so flat wall strips, table legs, and box edges are rejected.
   - **Residual recovery & fragment merging:** Any points unassigned after the AI-guided pass undergo a geometric residual recovery pass so half-cut, sparse, or partially occluded pipes missed by the neural network are still recovered without duplicating detected cylinders, and collinear fragments separated by clamps or gaps (`≤ 0.25 m`) are merged.
4. **Normal-Aligned Multi-Scale Cylinder Fitting (`CylinderFitter`):** Selected clusters are mapped back to up to `500,000` full-density points using `35 mm` spatial voxels (`ExtractDenseCluster`). Candidate axes are proposed from PCA, local neighbor surface-normal cross products, and Fibonacci directions, refined multi-scale (`3.0° → 1.0° → 0.3°`) with normal-to-radial alignment filtering, and solved via algebraic least-squares circle refinement (`8 mm` physical inlier tolerance).

**Key benefits of this combined architecture:**
- **Learned clutter suppression + deterministic guarantees:** PointNet++ filters scene context upfront, while geometric residual recovery guarantees high pipe-cluster recall even under partial scans or domain shift.
- **Instance-level multi-pipe metrology from a binary network:** A lightweight binary PointNet++ model scales cleanly to scenes with 1 to 15+ pipes of mixed radii (`18.6`–`124.2 mm`).
- **Interactive speed with full-density accuracy:** Segmentation runs quickly on a `35,000`-point preview while final RANSAC metrology maps labels back to up to `500,000` points.
- **Exact parametric outputs:** Deep learning alone does not yield millimeter-accurate radius, axis, or RMS error; normal-aligned RANSAC converts segmented points into calibrated geometric measurements.

---

## Features

### 1. AI PointNet++ & Multi-Pipe Segregation + RANSAC Inspection

- **Hybrid Deep Learning + Geometric Segregation (`SplitPage` — Default Home View):** Opens single- or multi-pipe scans cleanly (`.pcd` or converted LiDAR), then click **Pipe Identification** to run PointNet++ ONNX inference (`DeepSegEngine`) followed by 3D voxel clustering, planar obstacle stripping, residual recovery, and iterative RANSAC peeling (`PipeSplitter`), coloring each detected pipe cluster distinctly.
- **Interactive 3D Picking & Clutter Filtering:** Click any pipe directly in the 3D viewport or select it from the **DETECTED PIPES** list, optionally toggle **Hide background clutter**, and click **Isolate & Estimate Radius** (or double-click a cluster) to inspect that pipe alone.
- **Isolated Single-Pipe Fitting (`EstimatePage`):** Automatically fits the isolated cylinder (`CylinderFitter.Fit`), highlights rejected outliers with an `8 mm` physical tolerance (`MinPipeRadius = 15 mm`, `MaxPipeRadius = 380 mm`), and presents diameter, extent, axis vector, inclination, RMS error, and dynamic fit confidence.
- **Broad Format Ingestion:** Opens native `.pcd` (ASCII, binary, and LZF binary_compressed; the compressed reader accepts up to 512 MiB of uncompressed payload) files directly, and converts `.laz`, `.las`, `.ply`, `.xyz`, `.pts`, and `.e57` scans automatically using the bundled `Tools/lidar_to_pcd.exe` sidecar (`float64` origin-shifting to reduce floating-point precision loss on georeferenced scans). For E57 files, the converter reads the first scan. XYZ and PTS files must contain numeric 3D coordinates.

### 2. High-DPI Hardware-Accelerated 3D Viewport
- **Native Per-Monitor V2 HD Crispness:** Declared in `app.manifest` (`PerMonitorV2`) with dynamic `devicePixelRatio` canvas & 3D point scaling across high-DPI displays.
- **Color Modes & Viewport Overlays:** Switch between **AI Seg** (surface points and outliers from the cylinder fit), **Axis**, and **Depth** colormaps with active cyan segmented pills, adjust point size (`1 px` – `5 px`), and toggle **Fitted cylinder** (`Off` by default), **Show outliers** (`Off` by default), and **Reference grid** (`On` by default across all views).
- **Floating Toolbar Controls:** Quick top-left viewport actions for **Reset View** (default camera framing), **Fit to View** (re-center while preserving viewing angle), and **Auto-Orbit** toggle (on single-pipe view) or **Clear selection** (on Pipe Segregation).
- **Drag & Drop:** Drop any supported point cloud scan straight into the **Pipe Segregation** viewport or **Batch Processing** workspace.

### 3. Batch Processing, History, Console & Reporting
- **Multi-Pipe Batch Processing (`BatchPage`):** Queue multiple point clouds via **Add files** or drag-and-drop, replace or remove individual rows, choose **Sequential** or **Parallel** execution mode, **Stop batch** safely mid-run (reverting interrupted files back to `Queued` and automatically retrying any `Queued` or `Error` rows on the next **Start batch**), view total point count alongside detected **PIPES** count and radius range, and click **Inspect** on any completed item to open it directly in **Pipe Segregation**.
- **Persistent Measurement History (`HistoryPage`):** Automatically records single-pipe and batch measurements across sessions (`%LocalAppData%\RadiusXtract\history.json`), supports copying row summaries or re-opening source scans directly, clears history cleanly, and exports formatted `.csv` logs.
- **Workspace Navigation, Keyboard Shortcuts & Per-View Console:** In-session title-bar Back/Forward history (`Alt+Left` / `Alt+Right` or Mouse `X1` / `X2`), `Ctrl+O` to open/add scans, and `Esc` to dismiss Console or clear cluster selection (working across both UI lists and the 3D WebView2 viewport), draggable & 8-way resizable Console overlay with separate per-view log histories, and crash logs saved under `%LocalAppData%\RadiusXtract`.
- **Dynamic Fit Badges & Smart Report Exporting:** Confidence badge (**Good fit**, **Moderate fit**, **Low confidence**) reflects computed fit quality; copies formatted inspection reports or exports `RadiusXtract_Report_<file_name>.txt` via Windows **Save As** with automatic `(1)`, `(2)` conflict numbering.

### 4. Synchronized Units & Persistent Controls Settings
- **Live Unit Switching (`mm` / `m` / `in`):** Synchronized seamlessly across Home, Batch, Status Bar, and Settings. History records the unit used for each measurement.
- **Viewport Defaults:** Persisted toggles for **Auto-orbit**, **Show axis gizmo**, and **Load full density** (up to `500,000` points vs. `25,000`–`35,000`-point preview downsampling; toggling updates an already-open scan immediately).
- **Customizable 3D Controls:** Configure **Mouse orbit & pan mapping** (`Left: Orbit / Right: Pan` or `Left: Pan / Right: Orbit`), **Middle button drag** (`Pan`, `Orbit`, or `Disabled`), and **Invert scroll zoom**, saved automatically across restarts.

---

## System Prerequisites

1. **Operating System:** Windows 10 (version 19041+) or Windows 11 (`x64`).
2. **.NET SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (required only for building from source; the local self-contained publish includes the runtime).
3. **WebView2 Runtime:** Required for the 3D viewport. If missing, install from [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).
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
if (Test-Path "$env:LocalAppData\Microsoft\dotnet\sdk\10.*") {
    $env:DOTNET_ROOT = "$env:LocalAppData\Microsoft\dotnet"
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}

dotnet build RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64
dotnet run --project RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64
```

---

### Method 3: Local Self-Contained Unpackaged Build (`publish\RadiusXtract.exe`)

After cloning or downloading the GitHub repository ZIP, you can build a local self-contained `publish\RadiusXtract.exe` on Windows x64 (`RadiusXtract.csproj` includes compiled `*.xbf` XAML resources, `Assets/` including `pointnet2_ssg.onnx`, and `Tools/` automatically):

```powershell
# 1. Run regression tests & publish self-contained win-x64 build
dotnet test Tests\RadiusXtract.Tests.csproj -c Release
dotnet publish RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o publish

# 2. Launch the app
Start-Process ".\publish\RadiusXtract.exe"
```

### Default Setup on Any Fresh Computer
A Windows user profile with no saved preferences starts with the built-in defaults: millimeters (`mm`), **Auto-orbit** `On`, **Show axis gizmo** `On`, **Load full density** `Off`, **Reference grid** `On` everywhere (**Fitted cylinder** and **Show outliers** `Off` until toggled), standard mouse controls (`Left: Orbit / Right: Pan`, middle-drag `Pan`, invert scroll `Off`). User preferences (`settings.json`), measurement history (`history.json`), and crash logs are stored per Windows user under `%LocalAppData%\RadiusXtract`.

---

## How measurements are computed

- **Pipe Segregation** reads up to 500,000 scan points. The standard preview samples up to 35,000. Identification uses the current preview. If a density change invalidates the split, run Pipe Identification again.
- **Single-pipe inspection** fits the selected cluster. When a denser sample is available, the app maps the selection back to it using 35 mm voxels and the nearest preview point within 35 mm, including background points. The inspector classifies points within 8 mm of the fitted cylinder as surface points. Its standard viewport shows up to 25,000 points. Changing inspector display density redraws the preview without recording another measurement.
- **Batch** runs PointNet++ segmentation and multi-pipe clustering on a sample of up to 45,000 points and fits each detected cluster (`PointNet++ + Clustering + RANSAC`). If no cluster passes the split criteria, it attempts one whole-cloud fit on the loaded points (`PointNet++ + RANSAC Fallback`, with detected pipe count zero). A failed fit marks the row Error. The row’s point count comes from the source PCD header.

## Verification Dataset (`VerificationData/`)

Input XYZ coordinates are interpreted as meters. The inspector reports the axial span of the observed inliers; a partial scan can cover less than the physical pipe length. RMS is the root mean square of radial residuals for points within 8 mm of the final fitted surface. Fit confidence is a heuristic score: start with the percentage of inliers, subtract two percentage points per millimeter of RMS above 1 mm, and clamp to 0–99.8. A probability or measurement uncertainty would require separate calibration.

The automated regression suite (`20` xUnit tests) validates both the geometric `PipeSplitter` + `CylinderFitter` pipeline and the end-to-end hybrid `PointNet++ + PipeSplitter + CylinderFitter` pipeline against the seven numbered PCD fixtures and the `radius_mm` column of their companion CSVs. It checks cluster count and estimated radii (sorted by radius for multi-pipe scenes). The accepted radius errors are ±1.5 mm for the three single-pipe fixtures and ±2 mm for the four multi-pipe fixtures. These tolerances describe this test suite. Independent field accuracy, per-point segmentation accuracy, and performance across hardware require separate measurements.

| File | Description |
| :--- | :--- |
| `01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles.pcd` | Half-cut single pipe (`R = 43.7 mm`, `L = 1.1 m`) + ground-truth CSV |
| `02_single_pipe_R27.3mm_D54.6mm_with_wall_floor_table_box_sphere.pcd` | Single pipe (`R = 27.3 mm`) with walls, floor, table, box, sphere + CSV |
| `03_5pipes_...pcd` – `06_15pipes_...pcd` | Multi-pipe benchmark scenes (`18.6`–`124.2 mm`) with and without clutter + CSVs |
| `07_single_pipe_R61.8mm_D123.6mm_with_wall_only.pcd` | Single pipe (`R = 61.8 mm`) next to vertical wall plane + CSV |
| `sample_pipe.laz` | Sample for checking the bundled LiDAR converter |
| `pipe_single_R50mm.pcd`, `test_sample.pcd` | Additional single-pipe examples without companion reference tables |
| `real_pipe1_groundtruth_208mm.laz`, `real_pipe4_..._108mm.laz`, `real_pipe6_..._256mm.laz`, `real_plant_scene_pipe4_with_walls.laz` | Additional compressed scans; excluded from the numbered CSV regression comparisons |

---

## Project Architecture

```text
RadiusXtract/
├── .github/workflows/ci.yml         # Windows CI build & regression test workflow
├── RadiusXtract.sln                 # Visual Studio solution (x64 / ARM64)
├── RadiusXtract.csproj              # .NET 10 / WinUI 3, ONNX Runtime & publish config
├── app.manifest                       # PerMonitorV2 DPI awareness manifest
├── Assets/
│   ├── Models/
│   │   ├── pointnet2_ssg.onnx         # PointNet++ ONNX segmentation model
│   │   └── pointnet2_ssg.onnx.json    # Model metadata & normalization parameters
│   └── pointcloud_viewer.html         # Hardware-accelerated WebGL 2.0 3D renderer & gizmo
├── Helpers/
│   ├── Converters.cs                  # Shared UI brush cache, slide animations & XAML converters
│   ├── CylinderFitter.cs              # PCA axis discovery, algebraic least-squares circle fit & RANSAC peeling
│   ├── DeepSegEngine.cs               # PointNet++ ONNX Runtime inference engine
│   ├── PcdReader.cs                   # Buffered ASCII / Binary PCD v0.7 parser & uniform downsampler
│   ├── PipeSplitter.cs                # Hybrid PointNet++ + 3D voxel clustering, plane stripping & multi-pipe splitting
│   ├── PointCloudPickerHelper.cs      # Shared Windows file picker configured for LiDAR/PCD formats
│   ├── PointCloudViewportBridge.cs    # Shared WebView2 initialization, chunked streaming & camera bridge
│   ├── ResizeHandle.cs                # Cursor-aware 8-way resize grip control for Console overlay
│   ├── SaveFileDialogHelper.cs        # Windows Save As dialog with automatic conflict numbering
│   └── UnitConverter.cs               # Live mm / m / in conversion & formatting
├── Models/
│   ├── BatchFileItem.cs               # Batch queue item model (with replace/remove & pipe count)
│   ├── HistoryItem.cs                 # Persisted history run record
│   ├── HomeWorkspaceSnapshot.cs       # Back/Forward workspace state snapshot
│   ├── PipeCluster.cs                 # Segregated 3D pipe cluster metadata
│   └── PipeResult.cs                  # Single-pipe geometric & fit quality model
├── Services/
│   └── LidarConversionService.cs      # Converts .laz, .las, .ply, .xyz, .pts, and .e57 to PCD
├── Tools/
│   ├── lidar_to_pcd.exe               # Standalone Windows LiDAR-to-PCD converter sidecar
│   ├── lidar_to_pcd.py                # Python reference LiDAR converter script
│   └── requirements.txt               # Python converter dependencies (laspy[lazrs], numpy, plyfile, pye57)
├── VerificationData/                  # Single/multi-pipe .pcd & .laz verification files + CSVs
├── Tests/
│   ├── RadiusXtract.Tests.csproj      # Automated xUnit ground-truth verification suite
│   └── PipeRegressionTests.cs         # PointNet++ + PipeSplitter + CylinderFitter regression tests
├── ViewModels/
│   ├── AppShellViewModel.cs           # Navigation & global unit synchronization
│   ├── BatchViewModel.cs              # Batch queue & stats state
│   ├── EstimateViewModel.cs           # Isolated pipe telemetry & viewport control bindings
│   ├── HistoryViewModel.cs            # Persistent JSON history store & CSV export
│   ├── SettingsViewModel.cs           # Persisted viewport defaults, units & 3D mouse controls
│   └── SplitViewModel.cs              # Pipe Segregation cluster state & identification guards
├── Views/
│   ├── BatchPage.xaml(.cs)            # Parallel / Sequential batch processing UI
│   ├── EstimatePage.xaml(.cs)         # Isolated single-pipe 3D inspection view & WebView2 bridge
│   ├── HistoryPage.xaml(.cs)          # Actionable measurement history log UI
│   ├── SettingsPage.xaml(.cs)         # Two-column settings & 3D controls UI
│   └── SplitPage.xaml(.cs)            # Default Pipe Segregation & interactive 3D picking view
├── App.xaml(.cs)                      # Theme palette, unified control styles & AppData crash logging
├── MainWindow.xaml(.cs)               # Title bar, Back/Forward & shortcut navigation & per-view Console
├── LICENSE                            # MIT License (Copyright (c) 2026 Saptarsi Saha)
├── RadiusXtract_User_Manual.pdf       # Illustrated PDF User Guide (annotated workflows & controls)
└── README.md                          # Project documentation
```

---

## License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.
