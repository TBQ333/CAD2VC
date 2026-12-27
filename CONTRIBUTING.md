# Contributing to CAD2VC

Thank you for your interest in contributing to CAD2VC!

## Development Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Python 3.11+ (standard library only for the unit tests and Visual Components plugin)
- *(Optional, for live 3D layout verification)* Visual Components 5.1 or 5.2 installed locally

## Local Verification

Run the geometry engine build, self-test, and synthetic benchmark suite before opening a pull request:

```bash
dotnet build engine/CAD2VC.csproj -c Release
dotnet engine/bin/Release/net8.0/CAD2VC.dll selftest
python -B -m unittest discover -s benchmarks -p "test*.py"
```

## Privacy & Asset Policy

**Never commit** private or customer factory drawings, Visual Components layouts, proprietary models, or machine-specific indices:

- `*.dwg`, `*.dxf`, `*.vcmx`, `*.sqlite`, `*.onnx`, `*.pth`, `*.zip`
- `benchmarks/private_dwg/`, `benchmarks/out/`, `ai_bench/weights/`, `dist/`

Use synthetic fixtures under `benchmarks/` for all new test cases and regression reports.

## Submitting Changes

1. Fork the repository and create a focused branch from `main`.
2. Keep changes scoped and include synthetic test coverage for geometry, schema, or plugin fixes.
3. Open a pull request describing the problem, approach, and local verification results.
