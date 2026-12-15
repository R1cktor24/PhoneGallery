# Phone Gallery

Read-only Windows media inventory for Android devices over USB. Scan one portable device or a folder on your computer. The UI is Ukrainian. This release has no backup, upload, deletion or cloud integration.

## Run

Use Windows 10 or 11 with .NET Framework 4.8 or later. Unlock Android, connect a data cable and select **File transfer**. Choose the correct device in the list and click **Сканувати**. Click **Оновити** to refresh. **Обрати папку** scans a local directory. Search by file or folder name, choose a type, or click a column heading to sort. The top totals always refer to the full scan. A selected item can show a thumbnail if available.

## Build and verify

Install the .NET SDK (tested with 9.0.305), .NET Framework 4.8 targeting pack and Windows desktop build tools. No third-party packages are required. Run these commands in PowerShell from this directory.

```powershell
dotnet build Tests/Checks.csproj -c Release -p:UseSharedCompilation=false
.\Tests\bin\Release\net48\Checks.exe --ui
.\bin\Release\net48\PhoneGallery.exe
```

The checks create a temporary folder with synthetic files. The optional UI checks write a rendering to exercise.png in the current directory. Run from a scratch directory if you already have a file with that name. The regular checks do not read phone data. Use the GUI for a real device test.

## Architecture

- MainWindow.xaml and its code-behind handle discovery, scan cancellation, search, numeric sorting, totals and on-demand thumbnail display.
- Catalog.cs defines ISource and the folder source, classifies media and walks storage trees. Sizes are decimal (1 MB = 1,000,000 bytes). Items with missing sizes remain in the list. Only the known sizes contribute to the lower bound.
- PhoneSource.cs reads Windows Portable Devices (WPD) object IDs in batches and requests four properties for each object. It asks for GENERIC_READ. Device thumbnail streams are optional and limited to 4 MiB per request. No original media stream is requested over WPD.
- WpdInterop.cs contains a partial COM ABI for the Windows SDK interfaces. Keep the original method order, including unused slots.
- Tests/Checks.cs covers folder totals, storage roots, cancellation, inaccessible folders, type hints, native property bags and UI behavior.

## Limits

The catalog reflects what the Windows driver exposes. A device can omit hidden, private, managed or locked content. Drivers can present an empty tree, omit sizes or fail to return thumbnails. No independent Android inventory is available. Remote calls can delay cancellation. File type detection relies on WPD metadata and name extensions. It does not validate file contents. Images include screenshots, GIFs and other recognized graphics. Same-name and byte-identical files in different locations remain separate. The folder scanner skips reparse points. Results stay in memory until the next scan or exit.

## Hardware acceptance test

Use non-sensitive sample data. Compare a camera image, a screenshot and a video in different folders against the scan. Verify a file over 4 GB if available. Try a locked phone, a mid-scan disconnect and reconnect, and a second device with an SD card. Record counts and error states only. Hardware compatibility is unverified until these checks run.

[Windows Portable Devices](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/enumerating-content) · [Android USB transfer](https://support.google.com/android/answer/9064445?hl=en)
