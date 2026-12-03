<img src="docs/icon.png" width="96" alt="">

# DeskBridge

[한국어](README.md) | **English** | [简体中文](README.zh.md) | [日本語](README.ja.md) | [Español](README.es.md) | [Français](README.fr.md)

Use up to 4 PCs with one mouse and one keyboard (like Mouse Without Borders or Synergy).
Push the mouse past the edge of the screen and it moves on to the PC placed next to it.

- Up to 4 PCs, mixing Windows and Linux (X11)
- Mouse and keyboard sharing (including the Korean Han/Eng and Hanja keys)
- Clipboard sharing (text; images too between Windows PCs)
- File drag and drop (between Windows PCs): drag files in Explorer onto another PC's screen and drop them in any folder to copy them. While you carry files to another PC, a tag with the file icon and name (e.g. `report.pdf 외 2개`, "and 2 more") follows the cursor
- Screen layout: every PC's screen is drawn to scale by resolution; drag them to touch on any side (top/bottom/left/right). The layout is shared by all PCs
- Once one PC is connected to the others, the remaining PCs connect to each other automatically (every PC links directly to every other)
- First pairing finds PCs on the local network automatically; afterwards it reconnects on its own using remembered addresses, even after the network changes
- All traffic is encrypted and authenticated with a key derived from the password (AES-GCM, per-session keys)

The app's interface is in Korean. Menu and button names below are given in English with the Korean label in parentheses.

## Download

Get it from [Releases](../../releases).

- Windows: `DeskBridge.exe` (no install needed, .NET included)
- Linux x64: `deskbridge`

## Usage

### Windows
1. Run `DeskBridge.exe` on every PC. When asked to allow it through the firewall, choose **Yes** (예).
2. Enter the **same password** (8+ characters) on every PC (비밀번호).
3. On one PC, click **Find on this network** (같은 네트워크에서 찾기), tick the PCs to add, and save (저장). Those PCs also connect to each other automatically.
4. In the screen layout, drag each screen to match where your monitors actually are. A change made on one PC applies to all of them.

To remove a PC, select it in the **Connected PCs** (연결된 PC) list in Settings and click **Disconnect** (연결 해제).

Tray icon menu: **Disconnect / Reconnect** (연결 끊기 / 다시 연결), Settings (설정), Debug window (디버그 창), Exit (종료).
Press **Pause** to bring the mouse straight back to your own PC.
Running `DeskBridge.exe` again doesn't start a second copy; it opens the settings of the one already running.

### Linux (Xorg session)
```bash
sudo apt install libxtst6 xclip      # adjust for your distro
chmod +x deskbridge
./deskbridge setup                   # password, add/remove PCs, screen position
./deskbridge
```
Wayland sessions are not supported (choose an "Xorg" session on the login screen).
File drag and drop and image clipboard are not available on Linux.
If the ufw firewall is on, open the port: `sudo ufw allow 24850`.

## Using it across different networks

DeskBridge connects PCs directly, without a relay server. When PCs are on different networks, they must be able to reach each other through one of:

- A VPN such as [Tailscale](https://tailscale.com) (easiest; its addresses are remembered automatically once connected)
- IPv6
- Port forwarding on the router (TCP 24850)

You can also put a Tailscale IP or a domain name in **Address of a PC on another network** (다른 네트워크의 PC 주소) in Settings.

## Ports

- TCP 24850: connections
- UDP 24850: finding PCs on the local network

## Troubleshooting

- **PCs don't show up when searching**: make sure every PC runs the latest version and was allowed through the firewall. Set the network profile to "Private", or turn off AP isolation (wireless isolation) on the router.
- **The cursor is invisible on the other PC**: Windows hides the cursor on PCs with no mouse attached. While a PC is being controlled, DeskBridge turns on Windows "Mouse Keys" to force the cursor to show, and restores the setting afterwards. Meanwhile the numeric keypad may move the mouse.
- **A security warning appears on every launch**: exe files downloaded from the internet carry a "came from the internet" mark. DeskBridge removes that mark from its own exe on the first run, so the warning stops after that. Only a digitally signed exe avoids the warning on the very first run.

## Debug mode

- Windows: use **Debug window** (디버그 창) in the tray menu, or run `DeskBridge-debug.bat` (= `DeskBridge.exe --debug`).
  It shows this PC's live state (mode, cursor position, connections, screen layout) and the log as it grows. Turn on **Log every mouse move** (모든 마우스 이동 기록) to record each move.
- Linux: `./deskbridge --debug` prints the same to the terminal.
- Settings and log location: Windows `%APPDATA%\DeskBridge\`, Linux `~/.config/DeskBridge/` (`deskbridge.json`, `deskbridge.log`)

## Problems fixed so far and their causes

Real problems found during development. Check here if you see a similar symptom.

| Version | Symptom | Cause | Fix |
|---|---|---|---|
| v0.2 | PCs on the same router don't show up when searching | On first run the password is empty, so the Settings window opens first, and until it closed the app didn't answer search requests. With both PCs showing that window, neither could find the other. The network was also set to "Public", so the firewall blocked it | Answer searches even while Settings is open. Ask on first run whether to add a firewall allow rule |
| v0.2 | After one search, PCs are never found again | When the searching side closes first, Windows reports an error (ConnectionReset) to the answering side, and that error stopped the answering thread | Ignore that error and keep answering |
| v0.2 | The keyboard works but the cursor is invisible on the other PC | Windows hides the cursor on PCs with no mouse attached (e.g. laptops) | Turn on Windows "Mouse Keys" only while being controlled to force the cursor to show, then restore it |
| v0.3.2 | The same PC appears twice in the layout and connections keep re-establishing | Settings were saved next to the exe, so running the exe from another folder registered it as a new PC. The other PC remembered the old entries and kept connecting to them | Store settings in `%APPDATA%\DeskBridge\`, and drop old entries with the same machine name automatically |
| v0.3.3 | The cursor on the other PC races to a screen corner and stops | When the cursor reaches the edge, the app parks it hidden in the middle of the screen, but the mouse move that hit the edge was passed through and put the cursor back on the edge. From then on every move counted as a jump from the middle to the edge (about 960 px). The debug log showed it as jumps of about 1000 px per move | Swallow the move that crosses the edge, and measure movement from the real cursor position |
| v0.3.4 | On the controlled PC (laptop), opening DeskBridge's Settings and pressing its close (X) button freezes the mouse in place | Pressing a window's close button makes Windows run a "wait until the mouse button is released" loop inside that window's program, and the loop handles mouse messages only. DeskBridge injected incoming mouse input through that same UI thread, so the release that would end the loop could never be injected (deadlock). Other programs' close buttons were fine because their loop runs on their own thread | Inject incoming mouse and keyboard input directly from the network thread instead of the UI thread |
| v0.3.6 | Moving quickly back and forth between PCs while carrying files sometimes loses the files | Crossing an edge takes a moment to check what is being dragged. (1) Releasing the button during that check sent the release to the wrong PC, so the files were picked up but never dropped. (2) Heading for the edge right after grabbing a file finished the 0.45 s check before Explorer had started its drag | Hold a release made during the check and replay it as a drop on the PC where the cursor lands. Wait up to 0.9 s. Clear the "carrying" state as soon as the files are dropped on another PC |
| v0.3.8 | After connecting to a Linux PC with NoMachine, the layout shows a smaller resolution than the real one | The resolution was read only once at startup, and NoMachine changes it briefly while connecting | Linux checks the current resolution every second, Windows whenever display settings change; a change is sent to connected PCs |

## Limitations

- Mouse side buttons (back/forward), Ctrl+Alt+Del, and input to elevated (administrator) windows are not forwarded.
- Files dropped somewhere other than Explorer or the desktop are saved to the desktop. With several tabs in one Windows 11 Explorer window, files may go to the first tab's folder.
- At most 4 PCs. A PC with several monitors is treated as one large screen.
- To start at boot: press `Win+R` → `shell:startup` and put a shortcut to the exe there.

## Build

Requires the .NET 9 SDK.

```bash
dotnet publish DeskBridge -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
dotnet publish DeskBridge.Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
DeskBridge.exe --selftest            # self test (selftest.log)
```

## License

MIT
