# Imba-Context for Windows — preview 0.1.4

An initial native Windows edition for **Windows 11 on Intel/AMD x64 computers**. The installer includes the .NET runtime: no developer tools, terminal commands, or administrator password are needed for a normal per-user installation. Windows on ARM is not supported by this installer.

## Private pilot 0.1.3

See [Windows pilot instructions](PILOT.md) for the unsigned portable test build and its isolated checks. The optional Mac helper `share-pilot.command` runs alongside the pilot ZIP and its SHA-256 file. Use a trusted private Wi-Fi network. The link expires after one completed transfer or 15 minutes. Verify the hash directly against the Mac before extraction.

Eligible signed-in users can opt into automatic ElevenLabs Scribe v2 in Account. Each normal Stop sends the new recording through Imba in mono WAV parts of up to 12 minutes. Closing during recording, a failed meeting launch or a capture warning skips automatic submission. The default is off. Manual submission from the meeting requires confirmation, including retries. Text stays local until explicitly copied. Each submitted part can consume quota. The pilot admits separate [private transcription accounts](../docs/piloto-transcripcion.md). New consent covers Speechmatics US fallback if ElevenLabs declines the request.

## Public Windows preview 0.1.4

Choose **Windows** on the [Imba Context page](https://imba-products.pages.dev/context/) to download **Imba-Context-0.1.4-windows-x64-setup.exe**. Check the [release and checksum](https://github.com/galdea/Imba-Context/releases/tag/win-v0.1.4). This preview is unsigned. If Windows blocks the installer, stop and keep Windows security protections enabled.

Open the installer, choose Install and launch Imba Context from Start. Continue to the library for local use. To sign in, open **Account**, choose **Open Google sign-in**, use your own authorized address and enter the eight-digit code from your browser. You can also choose **Open Account** directly on the welcome screen. On Android, sign in separately with the same account. Only meetings saved to your account are available across devices. Sharing a network does not grant access to anyone else's library.

Uninstall through Windows Settings → Apps → Installed apps. Your local meeting library is retained.

The portable ZIP is an alternative: extract the whole folder first, then open Imba-Context.exe. Keep its neighboring files together. It uses the same local meeting library as the installed app.

## First meeting

1. Choose a microphone and meeting title. Select **Microphone only** to exclude sound from other applications. A fresh profile defaults to microphone and all computer audio.
2. For calls, review the computer audio setting before starting. This records **all sound playing through the Windows output device**, not just one selected meeting app. Tell participants before recording.
3. Start recording, write notes, then stop. Notes save automatically. Choose a transcription provider and Transcribe when you are ready.

Offline transcription uses an installed **Windows SAPI recognizer for the chosen offline language**. Availability varies by Windows installation; if no compatible recognizer is present, Imba-Context explains that limitation and never silently sends audio to a cloud provider. Optional Deepgram/Speechmatics detect Spanish and English automatically, including changes within a meeting. They use your own paid provider account, a validated API key, and separate consent. Speechmatics also requires a processing region and confirmation that account-level model training is disabled. Its submitted jobs can be resumed without another upload.

## Included in this edition

Microphone and optional computer-audio recording; local meeting library and projects; notes with autosave; search; audio playback; local or optional cloud transcription; Markdown export; audio deletion that keeps notes/transcripts. Credentials are protected with Windows DPAPI for the current user. Library: `%LOCALAPPDATA%\Hall-e`. Deleting audio removes local WAV/PCM files, not audio already sent to a cloud provider.

This is a Windows preview, with a separate version from macOS. The advanced macOS calendar/meeting integrations, app-specific audio capture, and optional AI integrations are not included. Offline SAPI recognition is not the same engine or quality as the macOS recognizer.

## Build and verify

Install the .NET 10 SDK and Inno Setup 6 on Windows. From the repository root:

```powershell
dotnet run --project windows/HallE.Core.Tests/HallE.Core.Tests.csproj -c Release
dotnet run --project windows/HallE.Windows.Tests/HallE.Windows.Tests.csproj -c Release
./windows/scripts/package.ps1
```

The package version defaults to `Directory.Build.props`. Packaging starts with a clean application payload so removed dependencies cannot leak into an update. The Windows workflow verifies storage, a self-contained installer, update/uninstall, the extracted portable ZIP, and the real WPF window in isolated temporary storage. Installation smoke checks run only on disposable GitHub-hosted Windows runners because installing and uninstalling the real product changes its installer registration. Startup checks never record sound or submit cloud jobs. Physical microphones, live-call synchronization, recognition accuracy, and paid cloud transcription still need an interactive Windows test. Checksums accompany each release artifact.

Publishing a `win-vX.Y.Z` tag matching `Directory.Build.props` runs these checks and publishes a Windows prerelease only after they pass. Windows releases preserve the macOS latest release. Existing published assets are never overwritten; fixes receive a new version.

## Microsoft Store (MSIX)

For Microsoft Partner Center submissions, package the self-contained x64 build as an MSIX on Windows 10/11 with the Windows SDK (`makeappx.exe` and `signtool.exe`):

```powershell
$env:MSIX_PACKAGE_NAME = "YourPartnerCenterIdentityName"
$env:MSIX_PUBLISHER = "CN=YOUR-PARTNER-CENTER-PUBLISHER-GUID"
./windows/scripts/package-msix.ps1
```

This stages [AppxManifest.xml](msix/AppxManifest.xml), the Store tile PNG assets under `msix/Assets/`, and produces `windows/artifacts/release/Imba-Context-<version>-windows-x64.msix` (plus `.sha256`). Partner Center accepts unsigned MSIX packages signed by Microsoft during Store certification, or pass `MSIX_CERT_PFX` for local sideload testing.
