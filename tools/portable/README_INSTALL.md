# CAD2VC for Visual Components @VC_VERSION@ / @EDITION@

Windows x64. This portable package uses a self-contained .NET 8 engine: no separate .NET install is needed. A licensed installation of the matching Visual Components release is required.

## Install and try

1. Completely extract the ZIP to an ordinary local folder; do not run the installer while browsing inside the ZIP. Close the matching Visual Components release.
2. From the extracted folder in PowerShell, run:
   
       powershell -NoProfile -File .\Install-CAD2VC.ps1

   If Windows denies an unsigned download, verify the published ZIP hash first and follow your organization's trusted-script procedure. The installer does not change execution policy, install services, or start any app. For a read-only validation, append -PlanOnly.
3. Restart Visual Components @VC_VERSION@. On Home, choose Python 3 > CAD2VC 一键布厂. With a new disposable layout, choose a local DWG/DXF, analyze, and review the plan before placing VERIFIED members. Review uncertain group/issue IDs separately.
4. Confirm placement from multiple views, including wall joints, apertures and gate posts. Close or undo the trial layout when finished. The command never automatically adopts components made by another session as its own.

The command file is installed in the Windows Documents known folder under Visual Components / @VC_VERSION@ / My Commands / Python 3. Version 5.1 and 5.2 use their own version folder and the Python 3 command menu. Payloads live under Local AppData / CAD2VC / @VC_VERSION@ / package-content-ID. The script never replaces a different command or payload. To switch between distinct packages of the same version, close VC and move your previous CAD2VC launcher aside first; leave every other file intact. Run the replacement installer and restart VC.

## Full and Lite

Full includes the approved 4,311-record offline top-view feature index. Lite does not include that index and gracefully abstains on unproven equipment. Both discover the engine and any bundled index without an absolute-path setting. The feature index is not a bundle of proprietary models. If exact, licensed, compatible local component files are available, the installed payload can accept a user-maintained config/asset_index.json under vc_plugin. It maps exact catalog IDs to approved local absolute component files. Keep that local file private. Missing or mismatched assets are reported; no lookalike is placed. Shape envelopes still come from the C# blueprint, not Python reconstruction from CAD.

**Validation boundaries:** packaged engine and plugin are checked headlessly with deterministic synthetic DWGs/DXFs and a mock VC host. Live VC 5.1/5.2 UI installation, proprietary model rendering and viewport performance are NOT_RUN. Only use your authorized plant drawings. Included vendor third-party notices are under notices/.

