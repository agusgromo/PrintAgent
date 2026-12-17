# PrintAgent

PrintAgent runs on each client computer. It reads the Medpointe print queue, downloads the PDF documents, and sends them to the local printers. For installation, configuration, troubleshooting, and logs, see [OPERATIONS.md](OPERATIONS.md).

## Build the installers

| Platform | Built on | Result |
| --- | --- | --- |
| Windows | A Windows computer | `artifacts\PrintAgent-Setup-Windows.exe` |
| macOS | GitHub Actions; no Mac needed | `PrintAgent-Setup-Mac-osx-arm64.dmg` and `PrintAgent-Setup-Mac-osx-x64.dmg` |

Each installer contains the code that is in the repository when you build it. Commit your changes first, and push them to GitHub before you build the macOS installers.

### Windows

#### Prerequisites

Install both on the Windows computer that builds the installer:

- [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) or later. Check it with `dotnet --version`.
- [Inno Setup 6 or 7](https://jrsoftware.org/isdl.php). By default, its compiler is `C:\Program Files (x86)\Inno Setup 6\ISCC.exe`. [Commercial use of Inno Setup requires a license](https://jrsoftware.org/ishelp/topic_purchase.htm).

#### Build

Run these commands in PowerShell from the repository folder:

1. Publish the agent as a single self-contained executable:

   ```powershell
   dotnet publish PrintAgent.csproj -c Release -r win-x64
   ```

   This creates `bin\Release\net10.0\win-x64\publish\PrintAgent.exe`, which is the file the installer packages.

2. Build the installer:

   ```powershell
   & "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" install-windows.iss
   ```

   If you installed Inno Setup in another folder, use that folder's `ISCC.exe`. Inno Setup prints `Successful compile` when it finishes.

3. Get the installer from `artifacts\PrintAgent-Setup-Windows.exe`.

Always run step 1 before step 2. Step 2 packages whatever step 1 last published, so skipping step 1 builds an installer with an older agent.

The installer works for both new installations and updates. During an update, it keeps the client's `appsettings.json`, so the configured port is preserved.

### macOS

The macOS installers are built by the **Build macOS installers** workflow on GitHub. You need write access to the repository to run it.

1. Push your commits to GitHub.
2. Open the repository on GitHub and select the **Actions** tab.
3. In the list of workflows on the left, select **Build macOS installers**.
4. Select **Run workflow** on the right. In **Use workflow from**, choose the branch to build, usually `master`. Then select the green **Run workflow** button.
5. Wait for the new run to appear in the list and finish with a green check mark. This takes about three minutes. If it fails with a red mark, open the run and then the **build** job to read the error.
6. Open the finished run. Under **Artifacts** at the bottom of the page, download **PrintAgent-macOS-installers**.
7. Extract the downloaded ZIP. It contains two installers:
   - `PrintAgent-Setup-Mac-osx-arm64.dmg` for Macs with Apple silicon (M1 or later).
   - `PrintAgent-Setup-Mac-osx-x64.dmg` for Macs with an Intel processor.

To find out which type of Mac a client has, choose **Apple menu → About This Mac**. **Chip Apple M…** means Apple silicon; **Processor Intel** means Intel.

GitHub deletes workflow artifacts after the repository's retention period, which is 90 days by default. To get the installers again after that, run the workflow again.

The installers have an ad hoc signature and are not notarized by Apple. The first time a client opens **PrintAgent Setup.app**, macOS may block it. To allow it, choose **System Settings → Privacy & Security → Open Anyway**.
