# Phone Gallery 0.2

An offline Windows media scanner and an Android companion for comparing local photos and videos. Both interfaces are in Ukrainian. The applications leave the original media untouched. Neither app transfers media to the cloud or creates a backup.

## Run

1. Install the local APK on Android 10 or later. Open Phone Gallery and allow access to photos and videos. Limited access is supported and flagged as incomplete.
2. Review individual folders, then tap **Зберегти список для ПК** and save **PhoneGallery.json** in the device's **Download** directory. Keep it private. The JSON contains filenames, relative folders, types and sizes.
3. On Windows 10 or 11 with .NET Framework 4.8 or later, start Phone Gallery. Unlock the phone, connect a USB data cable, choose **File transfer**, select the correct device and click **Сканувати**. Use **Оновити** to refresh the device list.
4. Use **Папки** to compare paths and adjust the current scan. Folder selection changes the totals. Name and type filters change the visible rows only. A preview is shown when a thumbnail is available.
5. Open **Звірити**. Editable total and video counts provide a quick comparison and never limit the number of files scanned. For a detailed check choose the intended report and **Зчитати з USB**. The report must exist when scanning. If the driver hides it, copy the JSON to Windows and use **Відкрити JSON з ПК**.

## Windows build and checks

Use a .NET SDK (tested with 9.0.305), .NET Framework 4.8 targeting pack and Windows desktop build tools. No third-party packages are required. Run from this directory in PowerShell.

```powershell
dotnet build Tests/Checks.csproj -c Release -p:UseSharedCompilation=false
.\Tests\bin\Release\net48\Checks.exe --ui
.\bin\Release\net48\PhoneGallery.exe
```

The checks create a temporary folder with synthetic data. UI checks write exercise.png to the working directory. Use a scratch directory if you have a file of that name. Automated checks never request a physical phone. The optional --qa flag is for the local emulator testing workspace only. It expects two complete reports with three images and one video under qa-storage, plus a restricted report under qa-partial/Download. Personal test data and signing keys are excluded from the repository.

## Android build

Use Windows PowerShell or PowerShell 7 on Windows. Set ANDROID_HOME to an Android SDK with platform 36 and build-tools 36.1.0, and JAVA_HOME to JDK 21. Run the following in a fresh build directory outside the repository. Choose a stable, private key folder.

```powershell
.\Android\Build.ps1 -BuildDirectory ..\apk-build -KeyDirectory ..\private-signing
```

The script compiles native Java and Android resources, aligns the APK, signs it with a local key, and verifies its signature. On first build it creates a PKCS12 key and a Windows user-protected password file. Keep both together and private. Use the same key for future updates and increment the version code. A new key produces a different app signature.

## Architecture and limitations

- Android queries local MediaStore image and video collections. The app excludes pending and trashed rows where supported. It has no Internet permission. Documents are written only after the user chooses a destination.
- The Windows WPD client requests read-only access. Catalog.cs enumerates objects, tracks selected albums by full paths and batches commits by directory to honor a late .nomedia marker. Media type comes from WPD with an extension fallback. Selecting a local folder also includes the files directly inside it.
- Both platforms match direct parent names by default, including DCIM and Camera. Duplicate leaf names remain separate. Known hidden, cache, temporary and trash directories are ignored. Android/media remains eligible. Edit the selection when a device uses different folder names. These local rules approximate the selected albums and do not read Google Photos settings.
- For a USB check the app recognizes PhoneGallery.json and numbered copies in Download or Downloads. The selected JSON is read in memory. Comparison.cs accepts version 1 UTF-8 reports up to 128 MiB and 500,000 entries. Sort and merge passes pair relative paths, types and byte counts with multiplicity. Storage labels are omitted from the key, so identical paths on multiple volumes may be indistinguishable. A missing size stays unverified. No media content hashes are calculated.
- Folder choices may reset on a new scan or restart. The two scans are snapshots at different times. Refresh both after edits. Driver restrictions, private data, hidden metadata, cloud-only items and changed permissions can cause discrepancies. A list match covers only the selected local inventories.

[Windows Portable Devices](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/enumerating-content) · [Android shared media](https://developer.android.com/training/data-storage/shared/media) · [Partial access](https://developer.android.com/about/versions/14/changes/partial-photo-video-access)
