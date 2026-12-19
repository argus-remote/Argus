# Argus Mobile - iOS shell

Minimal SwiftUI wrapper around the Argus mobile dashboard (`/mobile/`) using
`WKWebView`. No third-party dependency.

## Requirements

- macOS with Xcode 15+
- XcodeGen (optional, to generate the project from `project.yml`)

Building iOS apps is only possible on macOS: this folder cannot produce an IPA
on Windows.

## Build

With XcodeGen:

```bash
cd mobile/ios
xcodegen generate
open ArgusMobile.xcodeproj
```

Without XcodeGen: create a new iOS App project in Xcode named `ArgusMobile`,
add `App.swift`, `ContentView.swift`, `WebView.swift`, `Info.plist` and
`Assets.xcassets`, then set the bundle identifier and your signing team.

Select your device (or simulator) and run. For a physical device, set a
development team; the app expires after 7 days unless distributed through
TestFlight, the App Store, or a sideloading tool (AltStore, TrollStore, MDM).

## Usage

1. First launch asks for the server URL (`https://host:port`); it is remembered.
2. The wrapper opens `<server>/mobile/` - the same PWA as Safari.
3. Self-signed certificates show an explicit confirmation alert; they are never
   accepted silently.
4. File upload inputs use the iOS document picker.

## Limitations

- No Web Push in a WKWebView: install the PWA in Safari for notifications
  (iOS 16.4+).
- No element fullscreen or orientation lock in the wrapper, same as Safari.
- To change the server, delete the app (or clear its data).
