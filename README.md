# DeskBridge

마우스 하나, 키보드 하나로 PC를 최대 4대까지 함께 쓰는 프로그램입니다 (Mouse Without Borders / Synergy 같은 방식).
마우스를 화면 가장자리로 밀면 옆에 배치한 PC로 넘어갑니다.

- 최대 4대, Windows와 Linux(X11)를 섞어서 연결
- 마우스·키보드 공유 (한/영, 한자 키 포함)
- 클립보드 공유 (텍스트, Windows끼리는 이미지도)
- 파일 끌어다 놓기 (Windows끼리): 탐색기에서 파일을 끌고 상대 화면으로 넘어가 원하는 폴더에 놓으면 복사됩니다
- 화면 배치: 모든 PC의 화면을 해상도 비율대로 보여 주고, 끌어서 위/아래/왼쪽/오른쪽 어디든 붙일 수 있습니다. 배치는 모든 PC에 공유됩니다
- 한 PC가 다른 PC들과 연결되면 나머지 PC끼리도 자동으로 연결됩니다 (모든 PC가 서로 직접 연결)
- 처음에는 같은 네트워크에서 자동으로 찾아 연결하고, 이후 네트워크가 바뀌어도 기억한 주소로 자동 재연결합니다
- 모든 통신은 비밀번호에서 만든 키로 암호화·인증됩니다 (AES-GCM, 세션별 키)

## 내려받기

[Releases](../../releases)에서 받으세요.

- Windows: `DeskBridge.exe` (설치 없이 실행, .NET 포함)
- Linux x64: `deskbridge`

## 사용법

### Windows
1. 모든 PC에서 `DeskBridge.exe`를 실행합니다. 방화벽 허용을 물으면 **예**를 누르세요.
2. 모든 PC에 **같은 비밀번호**(8자 이상)를 입력합니다.
3. 한 PC에서 **같은 네트워크에서 찾기** → 추가할 PC들을 체크 → 저장. (그 PC들끼리도 자동으로 연결됩니다)
4. 화면 배치에서 각 화면을 끌어 실제 모니터 위치에 맞춥니다 (한 PC에서 바꾸면 모든 PC에 반영).

연결을 빼려면 설정의 **연결된 PC** 목록에서 고르고 **연결 해제**를 누르세요.

트레이 아이콘 메뉴: **연결 끊기 / 다시 연결**, 설정, 종료.
**Pause** 키를 누르면 마우스가 즉시 내 PC로 돌아옵니다.

### Linux (Xorg 세션)
```bash
sudo apt install libxtst6 xclip      # 배포판에 맞게
chmod +x deskbridge
./deskbridge setup                   # 비밀번호, PC 추가/해제, 화면 위치
./deskbridge
```
Wayland 세션은 지원하지 않습니다 (로그인 화면에서 "Xorg" 세션 선택).
Linux에서는 파일 끌어다 놓기와 이미지 클립보드를 지원하지 않습니다.

## 다른 네트워크에서 쓰기

DeskBridge는 중계 서버 없이 PC끼리 직접 연결합니다. 서로 다른 네트워크에 있을 때는 다음 중 하나로 PC들이 서로 닿을 수 있어야 합니다.

- [Tailscale](https://tailscale.com) 같은 VPN (가장 쉬움, 주소는 연결 때 자동으로 기억됩니다)
- IPv6
- 공유기 포트포워딩 (TCP 24850)

설정의 **추가 주소**에 Tailscale IP나 도메인을 넣어 둘 수도 있습니다.

## 포트

- TCP 24850: 연결
- UDP 24850: 같은 네트워크에서 PC 찾기

## 문제 해결

- **찾기에서 PC가 안 보임**: 모든 PC가 최신 버전인지, 방화벽 허용을 했는지 확인하세요. 네트워크 프로필을 "개인"으로 바꾸거나 공유기의 AP 격리(무선 격리)를 끄세요.
- **다른 PC에서 마우스 커서가 안 보임**: 마우스가 연결되지 않은 PC는 Windows가 커서를 숨깁니다. DeskBridge는 제어받는 동안 자동으로 '마우스 키'를 켜서 커서를 보이게 하고, 돌아오면 원래대로 되돌립니다. 이 동안 숫자 키패드가 마우스 이동으로 동작할 수 있습니다.

## 디버그 모드

- Windows: 트레이 메뉴 **디버그 창**, 또는 `DeskBridge-debug.bat`(= `DeskBridge.exe --debug`)으로 실행하세요.
  이 PC의 상태(모드, 커서 위치, 연결, 화면 배치)와 로그가 실시간으로 보입니다. **모든 마우스 이동 기록**을 켜면 이동 하나하나가 기록됩니다.
- Linux: `./deskbridge --debug` — 같은 내용을 터미널에 출력합니다.
- 설정과 로그 위치: Windows `%APPDATA%\DeskBridge\`, Linux `~/.config/DeskBridge/` (`deskbridge.json`, `deskbridge.log`)

## 제한 사항

- 마우스 옆 버튼(앞/뒤), Ctrl+Alt+Del, 관리자 권한 창에 대한 입력은 전달되지 않습니다.
- 파일을 탐색기나 바탕화면이 아닌 곳에 놓으면 바탕화면에 저장됩니다. Windows 11 탐색기 탭이 여러 개면 첫 번째 탭 폴더로 들어갈 수 있습니다.
- PC는 최대 4대까지입니다. 모니터가 여러 대인 PC는 전체를 하나의 화면으로 취급합니다.
- 부팅 시 자동 실행: `Win+R` → `shell:startup` 폴더에 exe 바로가기를 넣으세요.

## 빌드

.NET 9 SDK가 필요합니다.

```bash
dotnet publish DeskBridge -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
dotnet publish DeskBridge.Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
DeskBridge.exe --selftest            # 자체 테스트 (selftest.log)
```

## 라이선스

MIT
