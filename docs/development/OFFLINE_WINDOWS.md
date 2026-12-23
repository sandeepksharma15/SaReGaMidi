# Verify the offline Windows package

Use the Windows x64 self-contained ZIP. Extract the entire archive so the executable, the Models folder, the Hindi OCR data and the native libraries keep their relative paths. The packaged application includes .NET and WPF. Windows needs Media Foundation for recording import and the x64 Microsoft Visual C++ Redistributable for the OCR libraries. On systems that need these prerequisites, install them before disconnecting. [Microsoft Visual C++ Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist)

## Check a downloaded package

Download the ZIP and its matching `SHA256SUMS.txt` from the same release. From PowerShell 7, run the included verifier with the download paths. The script checks the ZIP checksum, runtime and native files, and pinned digests of all four bundled Demucs models. [SaReGaMidi releases](https://github.com/sandeepksharma15/SaReGaMidi/releases)

```powershell
& ".\SaReGaMidi\Test-WindowsPackage.ps1" -Path ".\SaReGaMidi-win-x64.zip" -ChecksumFile ".\SHA256SUMS.txt"
```

Use the actual ZIP name in the command. To exercise the exact extracted package with outbound traffic blocked for its executable, open an elevated PowerShell 7 session and run the verifier with the following additional arguments.

```powershell
& ".\SaReGaMidi\Test-WindowsPackage.ps1" -Path ".\SaReGaMidi-win-x64.zip" `
    -ChecksumFile ".\SHA256SUMS.txt" -RunOffline -Report ".\offline-verification.json"
```

The temporary Windows Firewall rule applies to the verification executable and is removed afterwards. The generated fixture checks Hindi OCR, the scan workspace and MIDI/PDF exports, Media Foundation decoding, solo import, and a two-second mixed import through all four local ONNX models. The JSON report records stage times and peak working set. The workflow uses generated fixtures without borrowing your real workspaces or application settings. You can also disconnect the Windows machine and run the extracted executable with `--verify-offline` followed by an absolute path for the JSON report.

## Workflow qualification and listening

The **Windows offline qualification** workflow runs the same check from `main` and retains the report with the run. The Windows alpha release workflow verifies the exact ZIP before publishing it. Neither diagnostic opens Mixcraft or listens to the output device. [Windows offline qualification runs](https://github.com/sandeepksharma15/SaReGaMidi/actions/workflows/windows-offline-qualification.yml)

On Windows, run the shipped executable with the network disconnected. Import a scan and a mixed recording, resume a saved workspace, and export both formats. Check that both entries show their score revision in **Artifacts**, then edit and save the score and check that earlier exports show a different revision. Open the MIDI in Mixcraft and compare tempo changes, pitch bends, theka, bass, other instruments and any drone track against the reviewed score. Open the PDF and check swaras, lyric marks and pagination.

Mixed imports support recordings up to 10 minutes. Solo imports support recordings up to 30 minutes. The four models occupy about 1.2 GiB in the package. Mixed separation runs locally on the CPU and needs additional working disk space for the source and stems. Runtime depends on recording length and hardware. The short verification fixture checks the runtime dependencies and export paths. Its timings are not a throughput estimate for a full song.
