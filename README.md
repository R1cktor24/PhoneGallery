# Phone Gallery

Browse Android photos and videos on Windows, compare inventories, and copy selected files over USB with SHA-256 verification. The Windows 0.5 preview works with the Android 0.3 companion. Both interfaces are in Ukrainian. Phone access is read-only. The applications do not upload media or run a background backup.

## Version history

| Version | What changed |
| --- | --- |
| 0.1 | Scan Android storage over USB or a local folder on Windows. Filter photos and videos, preview thumbnails and check file sizes. |
| 0.2 | Export a list of files from Android and compare it with the Windows scan by path, media type and byte count. |
| 0.3 | Include nested DCIM folders, explain excluded files and check for identical files within each folder using SHA-256. |
| 0.4 preview (Windows) | Copy a single file, a selection or the full scanned gallery to one folder. Review names and space, preserve available dates, track progress, cancel and retry with SHA-256 verification. |
| 0.5 preview (Windows) | Reconcile an existing flat archive and copy only new or pending files after a full scan. Save verification history locally and exclude conflicts from the automatic queue. |

## Copy only new files after a rescan

1. Run a complete scan of the USB device or a local test folder. Click **Резервне копіювання**. Backup uses all media in the completed scan, regardless of search and selection filters.
2. Click **Вибрати архів** and select a local folder. For an existing flat archive without a full history, choose one of two options.
   - **Швидко знайти нові** uses the completed scan and folder metadata without opening media streams. It offers files whose names and byte lengths are both absent from the archive. Name conflicts, numbered copies and matching sizes are held back. This can exclude a genuinely new file that has the same size as an unrelated copy. The list may include older files missing from the archive. The search has no date cutoff.
   - **Звірити наявний архів** compares content using SHA-256. This can read most of the phone over USB and the corresponding files on Windows. Keep both unchanged until completion. Stopping this initial check discards its partial results. To switch from quick results to this option, click **Оновити план** first.
3. Review the proposed names and available space. Check individual rows or filter the list and click **Позначити видимі**. Click **Копіювати лише нові** to copy just the checked new or pending files. Changed, missing, and ambiguous entries are displayed separately.
4. On the next connection, scan again and select the same archive folder. Choose quick search again if you have been using it. Quick transfers use the same SHA-256 copy verification and a separate local journal. Unchecked matches remain unverified. A completed full reconciliation takes precedence on future scans. Files with unchanged recorded metadata are skipped without reading their content. Files with incomplete metadata require review.
5. If a copy was interrupted, choose the same archive. An unused planned name can be retried. When an unconfirmed file of the expected length already exists at that name, click **Звірити перервані копії** to compare it with the source by SHA-256. A match updates the history without rewriting the file. A mismatch remains flagged for review.

## Copy a selection or the full gallery

1. Unlock Android, connect the USB cable, select **File transfer**, choose the device and click **Сканувати**. Wait for the scan to finish. Review warnings before continuing. Cloud-only files, inaccessible files and excluded folders are outside the scan.
2. Click **Вибрати всю галерею** to enable every scanned album, clear filters and check every eligible row. For a smaller transfer, tick individual files or use **Вибрати всі видимі** to add all rows matching the current search and filter. Marks persist across searches. Clear the search and select **Вибрані** to review them. **Зняти вибір** clears the selection. With no checkmarks, clicking one row selects it for a single copy.
3. Click **Копіювати на ПК** and then **Вибрати папку**. Start with an empty local folder outside the source and repository. Check the file count, available space, proposed names and skipped entries. The preview does not start a transfer.
4. Click **Почати копіювання**. The batch runs sequentially. The progress estimate includes reading, writing and verification. Use **Зупинити** to cancel after the current I/O call. Completed copies stay in place.
5. Review **Без підтвердження** and **Лише проблеми** before closing the window. Zero unconfirmed files covers only the selected scan. After a disconnect, reconnect, scan again and select the same files and destination. Each incomplete file restarts from the beginning. An existing file is counted as a match only after its size and SHA-256 agree with the source stream. This can take time over USB.

Batch copies go straight into one directory. Equal file names from different folders receive numeric suffixes such as `photo (2).jpg`. The plan reserves all original names before assigning suffixes. A changed selection may change the proposed names. Existing items with different content are left intact and reported. Review those files separately and choose a different folder if needed.

## Dates and gallery order

For a fresh copy with dates, use a new empty folder. In File Explorer, sort by **Date created** in descending order. Existing files keep their timestamps even when the SHA-256 check succeeds. An interrupted transfer started with this version can continue in the same folder.

- The scan and transfer queue show the newest available source dates first. The scan uses the [dates exposed by the device](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/object-properties) or local file dates. Reading every original over USB is unnecessary at this stage.
- For each new copy, `MediaDates.cs` uses the photo capture time from supported image metadata or the [movie header](https://developer.apple.com/documentation/quicktime-file-format/movie_header_atom) for supported videos. If unavailable, it tries the source's authored, created and modified times in that order. This sets **Date created**. **Date modified** retains the source modification time when available and otherwise uses the chosen date.
- Dates are applied to the new temporary file before readback verification. The media bytes and embedded metadata stay intact. The app interprets timestamps without a time zone in the PC's local time zone. Missing metadata, edits, identical timestamps and time zones can cause differences from the phone's gallery or the initial scan.
- Review **Лише проблеми** for missing or unconfirmed dates, even if all files passed SHA-256 verification. If the date is unknown, the copy keeps the timestamps assigned by Windows.

## Copy one file on Windows

1. For a local trial, click **Обрати папку** and choose a source folder containing test media. For USB, unlock Android, connect a data cable, choose **File transfer**, select the phone and click **Сканувати**. Copying works without an Android report or APK.
2. Select one row, click **Копіювати на ПК** and then **Вибрати папку**. Choose a trusted local folder outside the source and the repository. Avoid cloud-synced folders when keeping media offline.
3. Check the proposed path before clicking **Копіювати**. Both `DCIM/Camera/photo.jpg` and `Download/photo.jpg` would go to `Gallery/photo.jpg` if you select `Gallery`. No source folders are created. If that name is already taken, choose a different folder. Existing files are never replaced. The preview rejects unknown or zero lengths, unrecognized media extensions, invalid Windows names and destination paths containing reparse points.
4. The first progress bar pass measures bytes received. The second measures bytes read back from disk. **Зупинити** requests cancellation after the current I/O call. Wait for the result. A verified copy shows **Копію збережено й перевірено** and two matching SHA-256 values.
5. After a disconnect, reconnect, scan again and retry the file from the beginning. A cancelled or failed transfer attempts to remove only its own temporary file. A process crash or inaccessible disk may leave a `.phonegallery-*.part` file. Treat it as unverified.

## Scan and compare inventories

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
if ($LASTEXITCODE) { throw "Build failed" }
$checks = (Resolve-Path .\Tests\bin\Release\net48\Checks.exe).Path
$scratch = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
Push-Location -LiteralPath $scratch.FullName
try {
    & $checks --ui
    if ($LASTEXITCODE) { throw "Checks failed" }
} finally { Pop-Location }
.\bin\Release\net48\PhoneGallery.exe
```

The checks use synthetic data in the system temporary directory. They exercise streaming, name conflicts, path validation, disconnects, cancellation, same-length corruption, retry verification and planning a large batch. Date checks cover WPD values, EXIF offsets, movie headers, final timestamps, sorting and missing-date warnings. Automated checks never request a physical phone. Run UI checks in an empty scratch directory because they write PNG snapshots to the working directory. Keep local test output private.

The optional --qa flag with --ui is for the local emulator testing workspace. It expects two complete reports with three images and one video under qa-storage, a restricted report under qa-partial/Download, and the 0.3 fixture under qa-03 with nine eligible folders and eight selected media files. It also checks one image and one video from that fixture byte for byte. Personal test data and signing keys are excluded from the repository.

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

- The incremental backup planner compares complete source and archive inventories with verified copy records for one source and archive profile. It proposes transfers for new and pending files, and reports changes, missing copies and possible moves. It works entirely from metadata supplied by the caller and reserves destination names without opening media.
- The backup index stores one versioned JSON Lines journal per source and archive profile in `%LOCALAPPDATA%/PhoneGallery/BackupIndex`. It distinguishes pending entries from verified copies, preserving the actual file name, metadata, recorded SHA-256 digest and verification time. Each write is flushed. A damaged or incompatible index is rejected without replacing it.
- Initial archive reconciliation estimates source reads from sizes and compares SHA-256 within matching size groups. It records only unambiguous pairs and keeps unresolved files out of the automatic copy queue. The flat archive is opened read-only. The baseline is committed as one journal entry after a complete run.
- The backup window uses the same device semaphore and verified transfer as manual copying. Before each transfer it records the planned target and rechecks that the destination is free. Successful copies are recorded individually. A different device connection identity or archive folder starts a different profile.

- BatchWindow.xaml.cs prepares and reviews the selection before requesting the shared device semaphore. BatchPlan.cs assigns stable names for a fixed input set and checks available space. It runs VerifiedCopy.cs one file at a time. An I/O exception or repeated transfer failures halt the queue. The report stays in the window until it is closed.

- Android queries local MediaStore image and video collections. The app excludes pending and trashed rows where supported. It has no Internet permission. Documents are written only after the user chooses a destination.
- The Windows WPD client requests read-only access. Catalog.cs enumerates objects, tracks selected albums by full paths and batches commits by directory to honor a late .nomedia marker. Media type comes from WPD with an extension fallback. Selecting a local folder also includes the files directly inside it.
- Both platforms select the full DCIM subtree by default and match specific parent names elsewhere, including WhatsApp Images, WhatsApp Video and Background Eraser. The DCIM subtotal includes all eligible folders under that root, independent of checkboxes. Only selected folders appear in the export. Same-named folders remain separate. Known hidden, cache, temporary and trash directories are ignored. Android/media remains eligible. Edit the selection when a device uses different folder names. These local rules approximate the selected albums and do not read Google Photos settings.
- For a USB check the app recognizes PhoneGallery.json and numbered copies in Download or Downloads. The selected JSON is read in memory. Comparison.cs accepts version 1 UTF-8 reports up to 128 MiB and 500,000 entries. Sort and merge passes pair relative paths, types and byte counts with multiplicity. Storage labels are omitted from the key, so identical paths on multiple volumes may be indistinguishable. A missing size stays unverified. The inventory comparison uses metadata only.
- DuplicateCheck.cs groups selected files within each folder by media kind and known positive byte length. It streams only candidates into SHA-256 using bounded buffers. Each group of N matching hashes contributes N-1 repeats. Missing sizes, empty files, read errors and partial scans are flagged. The check excludes cross-folder duplicates and visually similar files with different bytes. No files are removed or combined.
- CopyWindow.xaml.cs uses the same device semaphore as previews and duplicate checks. CopyDestination.cs builds the preview and final path from the selected directory and the validated file name alone. It checks free space and name conflicts. VerifiedCopy.cs streams one IContentReader into a new temporary file in the target directory, counts bytes, hashes the incoming stream, flushes and closes the writer. It reopens the file and independently computes its SHA-256. Only matching sizes and digests allow a non-overwriting move. The source digest describes the bytes Windows received. Android does not compute a separate checksum. Free space can change during transfer. Use a private destination and leave its directory tree unchanged until completion.
- Folder choices may reset on a new scan or restart. The two scans are snapshots at different times. Refresh both after edits. Driver restrictions, private data, hidden metadata, cloud-only items and changed permissions can cause discrepancies. A list match covers only the selected local inventories.

[Windows Portable Devices](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/enumerating-content) · [Android shared media](https://developer.android.com/training/data-storage/shared/media) · [Partial access](https://developer.android.com/about/versions/14/changes/partial-photo-video-access)
