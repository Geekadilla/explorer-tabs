# Explorer Tabs

Explorer Tabs is a Windows tray utility that attempts to open new File Explorer windows as tabs in an existing Explorer window.

## Requirements

Windows 11 version 22H2 or later and .NET Framework 4.x. This is an early release; Windows Explorer changes may affect compatibility.

## Install and use

1. Download `ExplorerTabs.exe` from the release and put it in a permanent folder.
2. Run it. The app appears in the notification area; use the hidden-icons arrow if necessary.
3. Right-click its tray icon and select **Start with Windows** if desired. No installer or administrator access is required.

Hold **Shift** when opening a folder to keep it as a separate window. You can pause or exit from the tray menu. The first Explorer window on a virtual desktop opens normally. The app tries to preserve deliberate tab drags and leave unsupported windows alone.

The executable is unsigned, so Windows may show a publisher or SmartScreen warning. Only run releases you trust.

## Uninstall

Turn off **Start with Windows** in the tray menu, choose **Exit**, and delete the executable. To remove diagnostic logs, delete `%LOCALAPPDATA%\ExplorerTabs`.

## Build

Run `build.bat` on Windows with the .NET Framework compiler present at `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`. The build embeds `ExplorerTabs.ico`; the generated executable is not committed.

## How it works and limitations

The app polls for new Explorer windows, opens a tab in an existing window, and closes the new window only after the new tab reaches the same folder. It uses an undocumented Explorer command that may change in Windows updates. If conversion fails it attempts to leave the original window open; details are recorded in the tray menu's **Open log**. Logs may include local folder paths.

Version 0.1.0 is an early build. Functionality depends on Explorer internals and has not been comprehensively tested across Windows versions or configurations.
