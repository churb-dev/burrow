# Burrow

Three small Windows tools that stay out of the way until you press a shortcut.

| | Shortcut | What it does |
|---|---|---|
| **Storage** | Ctrl+Alt+S | A panel at the side of the screen showing what's filling your drive. Click a block to look inside, right-click to find it in its folder. |
| **Clipboard** | Ctrl+Alt+V | A panel of things you copied before. Click one to copy it again. Pin the ones you reuse. |
| **Games** | Ctrl+Alt+G | Every game on the PC, hours on each account, and a Play button. |

Change the shortcuts in Settings.

## Install

1. Download **BurrowSetup.exe** from the [latest release](../../releases/latest).
2. Run it and click **Install**.

It needs 64-bit Windows 11, or Windows 10 version 1903 or later, and no administrator rights. Remove it any time in Settings > Apps.

**"Windows protected your PC"?** Windows shows this for new apps that aren't signed with a paid certificate, and this one isn't. If you trust where you got the file, click **More info > Run anyway**. The full source code is here if you'd rather check it or build it yourself.

### VirusTotal scan

<!-- scan -->
[![VirusTotal result for v1.0](docs/virustotal/v1.0.png)](https://www.virustotal.com/gui/file/37c6f64d6c0b60c33a9392954de24feae0cffeaafac3e781bfb957030c45b75c)

v1.0, [live report](https://www.virustotal.com/gui/file/37c6f64d6c0b60c33a9392954de24feae0cffeaafac3e781bfb957030c45b75c)
<!-- /scan -->

## Good to know

- **Hours** count from the day you install it. Steam's own totals are included, and you can type in past hours for other accounts.
- **Accounts** are detected for Steam, Siege and other Ubisoft games, Valorant, Epic and Roblox. For anything else, click a session to say whose it was. Burrow never reads passwords or login tokens.
- **Overlays** show over borderless or windowed games, not over exclusive fullscreen.
- **Copies** are encrypted for your Windows account. It skips copies that password managers mark as private, and text that looks like a password, but it can't catch every password. You can pause saving at any time.
- **Privacy:** it never goes online. Everything is in `%LOCALAPPDATA%\Burrow`.

## Build it yourself

Windows includes the compiler: `powershell -ExecutionPolicy Bypass -File .\build.ps1`. Run the checks with `test.ps1`. `tests\real.ps1` tests with the real clipboard and a pretend game, and `tests\install-check.ps1` tests installing and removing.

To publish a new version, follow the steps at the top of `publish.ps1`.
