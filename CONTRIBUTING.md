# Contributing

Requires the .NET 8 SDK and Python 3.11+ (standard library only).

Before opening a PR, run:

```bash
dotnet build engine/CAD2VC.csproj -c Release
dotnet engine/bin/Release/net8.0/CAD2VC.dll selftest
python -B -m unittest discover -s benchmarks -p "test*.py"
```

Do not commit real CAD drawings, Visual Components layouts, model libraries, weights, or archives (`*.dwg`, `*.dxf`, `*.vcmx`, `*.sqlite`, `*.onnx`, `*.pth`, `*.zip`, `dist/`). Add regression coverage using synthetic fixtures in `benchmarks/`.

Keep PRs focused and note what you changed and how you verified it.
