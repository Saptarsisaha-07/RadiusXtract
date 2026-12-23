# RadiusXtract

> **Segment pipes and estimate cylinder radii from 3D point clouds using PointNet++, geometric clustering, and RANSAC.**

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue)](https://www.microsoft.com/windows)
[![Framework](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![UI](https://img.shields.io/badge/UI-WinUI%203-0078D7)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![AI](https://img.shields.io/badge/AI-PointNet%2B%2B%20ONNX-3dc7eb)](https://onnxruntime.ai/)
[![License](https://img.shields.io/badge/license-BSD--3--Clause-green)](LICENSE)

**Authors:** [RadiusXtract Contributors](AUTHORS) · **Manual:** [docs/RadiusXtract_User_Manual.pdf](docs/RadiusXtract_User_Manual.pdf)

---

## Overview

**RadiusXtract** (`v4.2.1`) is a Windows desktop application (WinUI 3, ONNX Runtime, WebGL 2 via WebView2) that detects cylindrical pipes in cluttered 3D point clouds and measures their outer radius (`15–380 mm`), diameter, length, axis, inclination, RMS error, and fit confidence.

---

## Pipeline

```text
Point Cloud (.pcd / LiDAR)
  └─▶ 1. Ingestion & Origin Shift (Tools/lidar_to_pcd.exe, PcdReader)
  └─▶ 2. Semantic Segmentation (DeepSegEngine + pointnet2_ssg.onnx)
  └─▶ 3. Multi-Pipe Clustering & Residual Recovery (PipeSplitter)
  └─▶ 4. Cylinder Fitting & Measurement (CylinderFitter)
```

1. **Ingestion (`LidarConversionService`, `PcdReader`):** Opens `.pcd` (ASCII, binary, LZF compressed) directly and converts `.laz`, `.las`, `.ply`, `.xyz`, `.pts`, and `.e57` via `Tools/lidar_to_pcd.exe`. Coordinates are shifted to the centroid in `float64` before `float32` serialization to preserve millimeter precision.
2. **Deep Segmentation (`DeepSegEngine`):** Partitions points into `0.5 m` cells (`[1, 2048, 3]` chunks) and classifies `pipe` vs. `background` points with PointNet++ (`Assets/Models/pointnet2_ssg.onnx`).
3. **Multi-Pipe Segregation (`PipeSplitter`):** Groups AI-filtered pipe candidates via 3D voxel clustering (`25 mm` grid), strips dominant planes (`15 mm` tolerance), peels touching cylinders, validates cross-section roundness (`eigMin/eigMax ≥ 0.06`, `≥ 25%` angular coverage), runs a geometric residual pass to recover partial or occluded pipes missed by the network, and merges collinear fragments (`≤ 0.25 m` gap).
4. **Cylinder Fitting (`CylinderFitter`):** Maps each selected cluster back to up to `500,000` loaded points (`35 mm` voxels), refines the cylinder axis multi-scale (`3.0° → 1.0° → 0.3°`) using surface-normal alignment, and solves an algebraic circle fit (`8 mm` inlier tolerance). Scans without a valid cylinder produce no measurement.

**Why combine these stages:** PointNet++ suppresses scene clutter, geometric clustering and residual recovery separate binary predictions into individual pipes without dropping partial scans, and RANSAC provides calibrated millimeter measurements.

---

## Key Features

- **Interactive Pipe Segregation (`SplitPage`):** Load or drag-and-drop scans, run **Pipe Identification**, toggle clutter visibility, and click any pipe in 3D or the list to isolate it.
- **Single-Pipe Inspection (`EstimatePage`):** Inspect radius, diameter, axial length, axis vector, inclination, RMS residual, and fit confidence; switch units live (`mm` / `m` / `in`); overlay the fitted cylinder or outliers; and copy or export `.txt` reports.
- **Batch Processing (`BatchPage`):** Process multiple scans sequentially or in parallel (`45,000`-point split sample, with whole-cloud RANSAC fallback if no multi-pipe cluster is found) and jump directly into any completed result.
- **History & Settings (`HistoryPage`, `SettingsPage`):** Persistent session history with CSV export (`%LocalAppData%\RadiusXtract\history.json`), configurable mouse controls, and toggleable preview density (`25k–35k` default vs. up to `500k` points).

---

## Prerequisites, Build & Run

**Requirements:** Windows 10 (19041+) or Windows 11 (`x64`), [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (for building from source), and [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).

### Visual Studio (2022 / 2026)
1. Clone `https://github.com/Saptarsisaha-07/RadiusXtract.git` and open `RadiusXtract.sln`.
2. Select **`Release`** (or **`Debug`**) and platform **`x64`**, then press **`F5`**.

### .NET CLI (Build, Test & Self-Contained Publish)
```powershell
# Run regression tests
dotnet test Tests\RadiusXtract.Tests.csproj -c Release

# Build and run from source
dotnet build RadiusXtract.sln -c Release
dotnet run --project src\RadiusXtract\RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64

# Publish standalone win-x64 executable to publish\
dotnet publish src\RadiusXtract\RadiusXtract.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o publish
Start-Process ".\publish\RadiusXtract.exe"
```

---

## Verification Data (`VerificationData/`)

All files in `VerificationData/` are **synthetic** benchmarks (coordinates in meters):

- **`Benchmarks/` (`01`–`07` `.pcd` + `_ground_truth.csv`):** Ground-truth fixtures covering half-cut single pipes (`43.7 mm`), cluttered single pipes (`27.3`, `61.8 mm`), and multi-pipe scenes (5 and 15 pipes, `18.6–124.2 mm`) with walls, floors, tables, boxes, and spheres.
  - The 20 xUnit tests in `Tests/PipeRegressionTests.cs` verify both the geometric path and the full PointNet++ hybrid pipeline within `±1.5 mm` (single pipe) and `±2.0 mm` (multi-pipe).
- **`Samples/`:** Synthetic LAZ benchmarks (`pipe1_208mm.laz`, `pipe2_108mm.laz`, `pipe3_256mm.laz`, `pipe4_with_walls.laz`, `sample_pipe.laz`) and extra `.pcd` files (`pipe_single_R50mm.pcd`, `test_sample.pcd`) for converter and end-to-end testing.

---

## Repository Structure

```text
RadiusXtract/
├── .github/workflows/ci.yml      # Windows CI build & test workflow
├── docs/
│   └── RadiusXtract_User_Manual.pdf
├── src/RadiusXtract/             # WinUI 3 application source
│   ├── RadiusXtract.csproj       # .NET 10 / WinUI 3 & ONNX Runtime project
│   ├── app.manifest              # PerMonitorV2 DPI manifest
│   ├── App.xaml(.cs)             # Application entry & theme styles
│   ├── MainWindow.xaml(.cs)      # Shell navigation & console overlay
│   ├── Assets/                   # pointnet2_ssg.onnx (+ .json) & WebGL 2 viewer
│   ├── Helpers/                  # CylinderFitter, DeepSegEngine, PipeSplitter, PcdReader, UI helpers
│   ├── Models/                   # PipeCluster, PipeResult, BatchFileItem, HistoryItem
│   ├── Services/                 # LidarConversionService
│   └── ViewModels/ & Views/      # Split, Estimate, Batch, History, Settings MVVM pages
├── Tests/                        # xUnit regression test suite
├── Tools/                        # lidar_to_pcd.exe, lidar_to_pcd.py, requirements.txt
├── VerificationData/             # Benchmarks/ (01-07 + CSVs) and Samples/ (.laz & extra .pcd)
├── RadiusXtract.sln              # Visual Studio solution
├── AUTHORS                       # Project contributors
└── LICENSE                       # BSD 3-Clause License
```

---

## License

Licensed under the **BSD 3-Clause License** — see [LICENSE](LICENSE) and [AUTHORS](AUTHORS).
