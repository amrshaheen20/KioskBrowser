# KioskBrowser

A simple and secure browser for Windows kiosks and shared computers.

## Features

- Block unwanted websites and content.
- Protect settings with an admin PIN.
- Custom home page with clock, search, shortcuts, and file browsing.
- Multiple tabs, bookmarks, and browsing history.
- Zoom and Picture-in-Picture support.
- Support for Chrome extensions.
- Automatically restart if the browser crashes.
- Shutdown or restart options.
- Automatic updates from GitHub.
- Light and dark themes.
- Built-in logs and diagnostics.

## Requirements

- Windows 10 or 11.
- WebView2 Runtime.
- Visual Studio 2022 or .NET 8 SDK.

## Build

```powershell
dotnet build -c Release -f net8.0-windows
```