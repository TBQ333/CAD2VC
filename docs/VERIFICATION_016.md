# CAD2VC 016 verification

## Compare layouts

Run the same input twice with matching units, profile and review settings. Keep the inputs, output directories, review exports and screenshots local. From the repository root run `py -3.11 -B benchmarks/comparison/compare_layouts.py old/blueprint.v1.json new/blueprint.v1.json`. Additional old/new pairs can follow. The tool checks the source digest, reports aggregate changes by source references and checks the new diagnostic ledger. It does not open drawings or transmit data.

Check changed spans in their local slices. A split or merged span can change source ownership while retaining the same extent. Compare union length, corners, width and height, clearances at openings, transport borders and equipment envelopes before accepting. Include positive and negative examples from multiple drafting conventions. Record missed and extraneous objects against independently annotated references. A successful placement check alone cannot establish class accuracy or recall.

## Review in VC

After assembly, use “导出当前候选复核表”. The path field points to a local CSV grouped by 50 m cells. Locations identify a diagnostic focus, which may represent several instances. Only matched source references or a measured covering column link a diagnostic to scene objects. Shared geometry does not establish that a complete wall or fence was recovered.

Enter the G identifier in the issue field. “打开复核组切片” opens an available local cutout. Extra diagnostic slices are bounded to 512 groups. Enter 干扰, 遗漏, 已核实 or 重开, then click “记录本组判断并更新表”. These local annotations cannot approve placement. Export again after replacement, undo or clear. Keep the CSV closed while updating it.

## Synthetic boundary regression

From a PowerShell prompt at the repository root, run the independent checks in a fresh temporary build directory. The harness is outside the production binary.

```powershell
$test = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Get-ChildItem engine -File -Filter *.cs | Copy-Item -Destination $test
Copy-Item benchmarks/Boundary016.cs $test
(Get-Content engine/CAD2VC.csproj -Raw).Replace('<OutputType>', '<StartupObject>Cad2Vc.Spatial</StartupObject><OutputType>') | Set-Content "$test/Test.csproj" -Encoding utf8
dotnet run --project "$test/Test.csproj" -c Release
```

The matrix checks mirrored and rotated survey splits, oblique concave guards, opposing labels, intersecting equipment and real breaks in wall bearings. Use a separate VC layout to validate the native scene and clearance after each change. Confirm that the original objects survive undo and clear.
