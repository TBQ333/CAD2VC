# Security Policy

## Reporting a Vulnerability

If you discover a security issue in CAD2VC (for example, unsafe path handling, malformed DXF/DWG parser crashes, or unintended code execution risks when loading external components), please report it privately through GitHub's **Security Advisories** feature on this repository rather than opening a public issue.

## Safe Component Loading Notice

Visual Components `.vcmx` component files may execute embedded Python scripts when loaded inside Visual Components. CAD2VC enforces explicit user confirmation before loading user-specified or local library models — **only load `.vcmx` assets from sources you trust.**

## Supported Versions

- `main` (current `0.15.x` line): actively maintained
- `stable/014` (`0.14.x`): historical reference branch
