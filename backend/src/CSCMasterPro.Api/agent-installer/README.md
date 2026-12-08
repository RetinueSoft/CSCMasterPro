# Shop Agent installer (served on Config > Storage)

`CSCMasterPro.Agent-Setup.exe` and `version.txt` go here; they are not in git.

- Server image: the GitHub build puts them here (`.github/workflows/agent-installer.yml`).
- This PC: `powershell -ExecutionPolicy Bypass -File deploy\build-agent-installer.ps1 -CopyToApi`.
