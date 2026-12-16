# Phone Gallery 0.3

An offline Windows media scanner and an Android companion for comparing local photos and videos. Both interfaces are in Ukrainian. The applications leave the original media untouched. Neither app transfers media to the cloud or creates a backup.

## Version history

| Version | What changed |
| --- | --- |
| 0.1 | Scan Android storage over USB or a local folder on Windows. Filter photos and videos, preview thumbnails and check file sizes. |
| 0.2 | Export a list of files from Android and compare it with the Windows scan by path, media type and byte count. |
| 0.3 | Include nested DCIM folders, explain excluded files and check for identical files within each folder using SHA-256. |

## Run

1. Install the local APK on Android 10 or later. Open Phone Gallery and allow access to photos and videos. Limited access is supported and flagged as incomplete.
2. Use **Як пораховано** to inspect Android query results, exclusions and the DCIM subtotal. **Усі** selects every eligible folder. **Типові** restores the default folders. Review the selection, then tap **Зберегти список для ПК** and save **PhoneGallery.json** in the device's **Download** directory. Keep it private. The JSON contains filenames, relative folders, types and sizes.
3. On Windows 10 or 11 with .NET Framework 4.8 or later, start Phone Gallery. Unlock the phone, connect a USB data cable, choose **File transfer**, select the correct device and click **Сканувати**. Use **Оновити** to refresh the device list.
4. Use **Папки** to compare paths and adjust the current scan. Folder selection changes the totals. Name, type and **Увесь DCIM** filters change the visible rows only. Use **Вибрати всі** to include every eligible folder. A preview is shown when a thumbnail is available.
5. Open **Звірити**. Enter a local total and optionally its video count for a quick comparison. The ±20 indicator applies to manual counts only. The detailed check always compares individual entries. For a detailed check choose the intended report and **Зчитати з USB**. The report must exist when scanning. If the driver hides it, copy the JSON to Windows and use **Відкрити JSON з ПК**.
6. For an optional duplicate check, open **Повтори в папках** on Windows. The dialog estimates the amount of data to read. Press **Перевірити SHA-256** to read the candidate files. The first tab summarizes counts per folder. The second tab lists matching files. The main totals, JSON and folder selection stay unchanged.

## Windows build and checks

Use a .NET SDK (tested with 9.0.305), .NET Framework 4.8 targeting pack and Windows desktop build tools. No third-party packages are required. Run from this directory in PowerShell.

```powershell
dotnet build Tests/Checks.csproj -c Release -p:UseSharedCompilation=false
.\Tests\bin\Release\net48\Checks.exe --ui
.\bin\Release\net48\PhoneGallery.exe
```

The checks create a temporary folder with synthetic data. UI checks write exercise.png and copies.png to the working directory. Run them in a scratch directory. Automated checks never request a physical phone. The optional --qa flag is for the local emulator testing workspace only. It expects two complete reports with three images and one video under qa-storage, a restricted report under qa-partial/Download, and the 0.3 fixture under qa-03 with nine eligible folders and eight selected media files. Personal test data and signing keys are excluded from the repository.

## Android build

Use Windows PowerShell or PowerShell 7 on Windows. Set ANDROID_HOME to an Android SDK with platform 36 and build-tools 36.1.0, and JAVA_HOME to JDK 21. Run the following in a fresh build directory outside the repository. Choose a stable, private key folder.

```powershell
.\Android\Build.ps1 -BuildDirectory ..\apk-build -KeyDirectory ..\private-signing
```

The script compiles native Java and Android resources, aligns the APK, signs it with a local key, and verifies its signature. On first build it creates a PKCS12 key and a Windows user-protected password file. Keep both together and private. Use the same key for future updates and increment the version code. A new key produces a different app signature.

Run the Android folder rules test on a desktop JDK from the repository root.

```powershell
$classes = New-Item -ItemType Directory -Force -Path ..\rules-test
& "$env:JAVA_HOME\bin\javac.exe" -encoding UTF-8 -d $classes.FullName Android/src/ua/phonegallery/check/GalleryRules.java Android/tests/GalleryRulesTest.java
& "$env:JAVA_HOME\bin\java.exe" -cp $classes.FullName ua.phonegallery.check.GalleryRulesTest
```

## Architecture and limitations

- Android queries local MediaStore image and video collections. The app excludes pending and trashed rows where supported. It has no Internet permission. Documents are written only after the user chooses a destination.
- The Windows WPD client requests read-only access. Catalog.cs enumerates objects, tracks selected albums by full paths and batches commits by directory to honor a late .nomedia marker. Media type comes from WPD with an extension fallback. Selecting a local folder also includes the files directly inside it.
- Both platforms select the full DCIM subtree by default and match specific parent names elsewhere, including WhatsApp Images, WhatsApp Video and Background Eraser. The DCIM subtotal includes all eligible folders under that root, independent of checkboxes. Only selected folders appear in the export. Same-named folders remain separate. Known hidden, cache, temporary and trash directories are ignored. Android/media remains eligible. Edit the selection when a device uses different folder names. These local rules approximate the selected albums and do not read Google Photos settings.
- For a USB check the app recognizes PhoneGallery.json and numbered copies in Download or Downloads. The selected JSON is read in memory. Comparison.cs accepts version 1 UTF-8 reports up to 128 MiB and 500,000 entries. Sort and merge passes pair relative paths, types and byte counts with multiplicity. Storage labels are omitted from the key, so identical paths on multiple volumes may be indistinguishable. A missing size stays unverified. The inventory comparison uses metadata only.
- DuplicateCheck.cs groups selected files within each folder by media kind and known positive byte length. It streams only candidates into SHA-256 using bounded buffers. Each group of N matching hashes contributes N-1 repeats. Missing sizes, empty files, read errors and partial scans are flagged. The check excludes cross-folder duplicates and visually similar files with different bytes. No files are removed or combined.
- Folder choices may reset on a new scan or restart. The two scans are snapshots at different times. Refresh both after edits. Driver restrictions, private data, hidden metadata, cloud-only items and changed permissions can cause discrepancies. A list match covers only the selected local inventories.

[Windows Portable Devices](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/enumerating-content) · [Android shared media](https://developer.android.com/training/data-storage/shared/media) · [Partial access](https://developer.android.com/about/versions/14/changes/partial-photo-video-access)
