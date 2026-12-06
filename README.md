<p align="center"><img src="logo/logo-256.png" width="96" alt="Peyk logo"></p>
<h1 align="center">Peyk</h1>
<p align="center">Fast file and folder transfer between two Windows computers on the same network.<br>Written for folders that contain thousands of small files.</p>

<p align="center"><img src="docs/screenshot.png" width="820" alt="The Peyk window: files to send and receiver selection on the left, the receiver code on the right, transfer network selection at the top"></p>

*Türkçe: [README.tr.md](README.tr.md)*

## What it does

- **No internet, account or installation.** Open `Peyk.exe` on both computers; one sends, the other receives. Every window is a sender and a receiver at the same time.
- **Fast with many files.** File metadata is negotiated in batches of 512 in a single round trip, and content flows over 8 connections at once. There is no separate request per file.
- **Resumes where it stopped.** When the same transfer is started again, files the receiver already has with the same size and date are skipped. If the connection drops, the app retries twice on its own.
- **You pick the transfer network in the app.** If your computer is on the internet through one Wi-Fi network and you want to send files over another one (say, a faster router with no internet), just select it: Peyk switches Wi-Fi to that network for the transfer and switches back when it is done.
- **Finds the receiver by itself.** Open Peyk windows on the same network are listed; you do not type addresses.
- **Speed test.** Measures what the link between the two computers really carries, without writing to disk.

## Know this before you use it

- **Data is not encrypted.** Files travel in the clear. The 6-digit code on the receiver's screen only prevents sending to the wrong computer and receiving from someone you do not know; it is no protection against someone listening on the same network. Use Peyk only on a network you trust (your home, your own router).
- **Files with the same name are overwritten.** If a file already exists at the same path on the receiver with a different size or date, the incoming file replaces it.
- **Windows 10/11 (64-bit) only.** The interface is available in English and Turkish; it follows the Windows display language and can be changed in the window.
- **The executable is not code-signed.** Windows SmartScreen shows an "unknown publisher" warning on first run.
- **Large files and dropped connections:** if the connection drops, the unfinished file is sent again from the start; completed files are not resent.
- **The receiver cannot stop a transfer.** Only the sending side can stop one in progress.
- **Early release.** So far it has been tried on a single setup (one desktop, one laptop).

## Download and run

1. Download the zip from the [releases page](../../releases/latest) and unpack it into a folder on both computers. `Peyk.exe` and the `hizli` folder next to it must stay together.
2. Open `Peyk.exe` on both computers. Windows Firewall asks for permission on first run; allow it for private networks. Peyk uses TCP and UDP port 47600.
3. On the sending computer, drag files and folders into the window and press **Send**. The receiver is found automatically.
4. On the first transfer Peyk asks for the code shown in the receiver's window. You enter it once; it is remembered after that.

Incoming files are saved to `Downloads\Peyk` by default; the folder can be changed in the window.

## The two-router setup

Peyk started from this setup: one router that provides internet, and a second, faster router that is not connected to the internet and is used only to carry files.

- The desktop is wired to the second router and stays on the internet over Wi-Fi. Its transfer network is **Wired** or **Automatic**.
- On the laptop, the transfer network is the second router's Wi-Fi. When you press Send, Peyk switches Wi-Fi to that network and returns to the internet network when the transfer ends.

For the Wi-Fi switch to work, that network must be saved in Windows (connect to it once by hand and enter its password).

## Fast mode

If the `hizli` folder is next to `Peyk.exe` and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) is installed, Peyk restarts itself through `dotnet.exe`; the log in the window then says "Fast mode".

This comes from a measurement: the same code was several times faster at writing many small files into user folders (for example Downloads) when it ran inside `dotnet.exe`. We think the cause is the extra checking Windows Defender applies to programs it does not recognise, but this was not confirmed by turning Defender off. Fast mode only affects the side that **receives** files, and it is optional; without .NET installed Peyk runs as it is.

## Measurements

These are single measurements taken during development, not a comparative benchmark.

| Situation | Result |
|---|---|
| One 13.7 GB file; from a laptop on Wi-Fi (link speed 2402 Mbps) through a router to a desktop wired at 1 Gbps | about 100 MB/s (close to the limit of the 1 Gbps cable) |
| On one computer, thousands of small files written to the Downloads folder, fast mode on | about 5,000-7,700 files per second |
| The same test, fast mode off | about 1,700 files per second |

No measurement between two computers with a many-file folder has been made yet.

## How it works

- The receiver listens on TCP port 47600 and answers UDP broadcast queries on the same port with its name.
- The sender opens 8 connections. Each one first passes a check based on the code (HMAC-SHA256; the code itself is never sent over the network).
- Files are split into batches of at most 512 files or 32 MB. The sender transmits the paths, sizes and dates of a batch; the receiver answers "send", "already here" or "rejected" for each file; then the content of the requested files follows back to back.
- The receiver checks every path: paths that leave the save folder, contain a drive letter or a reserved device name are rejected.
- A file's date is written last. An unfinished file therefore has the wrong date and counts as missing on the next attempt.

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build uygulama\Peyk.csproj -c Release          # the windowed app
dotnet build konsol\peyk-konsol.csproj -c Release     # the console version
powershell -ExecutionPolicy Bypass -File yayinla.ps1  # builds the dagitim\Peyk release folder
```

Folder and file names, identifiers in tests, and code comments are in Turkish.

| Folder | Contents |
|---|---|
| `motor/` | The transfer core: protocol, sender, receiver, receiver discovery, Wi-Fi switching. Both projects compile this source. |
| `uygulama/` | The windowed app (Windows Forms). |
| `konsol/` | The console version and the built-in self-tests. |
| `sinama/` | Automated window-to-window test script. |
| `logo/` | Logo files and the script that draws them from a single definition. |

Tests:

```powershell
peyk-konsol selftest                                                               # self-tests of the core
powershell -ExecutionPolicy Bypass -File sinama\pencere-sina.ps1 -Exe <Peyk.exe>   # transfer between two windows
```

The `Peyk.exe` options that start with `--oto-`, and `--goruntu`, exist only for these tests.

## License

[MIT](LICENSE).
