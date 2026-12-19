# Argus Mobile - Android shell

Minimal native Android wrapper around the Argus mobile dashboard (`/mobile/`).
It uses only the platform `WebView`: no AndroidX, no third-party dependency.

## Requirements

- JDK 17
- Android SDK platform 34 (compileSdk 34, minSdk 24)
- Gradle 8.7+ or Android Studio (the Gradle wrapper JAR is not checked in)

## Build and install

```powershell
cd mobile\android
gradle assembleDebug
adb install app\build\outputs\apk\debug\app-debug.apk
```

Without `adb`, copy the APK to the phone and allow installation from unknown
sources. A release build needs your own signing key:

```powershell
gradle assembleRelease
```

## Usage

1. First launch asks for the server URL (`https://host:port`); it is remembered.
2. The wrapper opens `<server>/mobile/` - the same PWA as the browser.
3. Self-signed certificates show an explicit confirmation dialog; they are never
   accepted silently.
4. File upload inputs use the Android document picker.

## Limitations

- No Web Push in a WebView: install the PWA from Chrome for notifications.
- Blob downloads (PNG screenshots, video clips) are shown in the app; use the
  share button or install the PWA for native downloads.
- To change the server after a successful load, clear the app data.

The PWA installed from Chrome remains the recommended path; this shell is for
users who want an APK.
