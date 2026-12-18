# DotPad PowerPoint Bridge

[English](README.md) | 한국어

**[Windows 64비트 최신 ZIP 다운로드](https://github.com/jooyoungseo/dotpad-powerpoint-bridge/releases/latest/download/DotPadPowerPointBridge-win-x64.zip)** · [릴리스 설명과 SHA-256](https://github.com/jooyoungseo/dotpad-powerpoint-bridge/releases/latest)

직접 빌드할 필요가 없습니다. ZIP 전체를 풀고 폴더 안의 `DotPadPowerPointBridge.exe`를 실행하세요.

Windows용 PowerPoint 발표를 DotPad X에 점자로 보여 주고, DotPad 버튼으로 발표를 넘기는 휴대용(portable) 프로그램입니다.
[jy-a11y](https://github.com/jooyoungseo/jy-a11y)(Reveal.js용 DotPad 발표 도구)의 셀 배치, 키, 상태줄, 타이머 규칙을 PowerPoint로 옮겼습니다.

```
PowerPoint  ⇄  DotPadPowerPointBridge.exe (별도 프로세스, C#/.NET 10, WPF)  ⇄  DotPad Windows SDK 3.0.2  ⇄  DotPad X
```

- PowerPoint 추가 기능이 아니며 등록·설치가 필요 없습니다. 발표 파일에 매크로를 넣거나 파일을 저장하지 않습니다.
- 브라우저, 로컬 웹 서버, Web Bluetooth를 쓰지 않습니다.
- 관리자 권한 없이 폴더째 복사해 실행합니다.
- 화면 언어는 한국어와 영어입니다. 기본은 Windows 표시 언어를 따르고(한국어 Windows면 한국어, 그 밖에는 영어), 설정 창의 **언어 / Language**(Alt+Y)에서 바꿀 수 있습니다.

## 현재 슬라이드만 읽기

처음에는 현재 슬라이드 5줄과 다음 슬라이드 2줄 사이에 구분선이 있습니다. **F2와 F3을 함께 눌렀다 떼면** 구분선과 다음 슬라이드가 사라지고 현재 슬라이드가 8줄을 모두 씁니다. 다시 누르면 분할 보기로 돌아갑니다. 슬라이드를 넘겨도 선택한 보기를 유지합니다.

## 문서

- [사용 설명서](docs/사용설명서.md)
- [지원 범위와 알려진 제한](docs/지원-범위와-제한.md) — 실장치로 확인하지 못한 항목 포함
- [조사 결과와 설계 판단](docs/조사-및-설계.md)
- [시험 결과](docs/테스트-결과.md)
- [빌드, 시험, 배포](docs/빌드-및-배포.md)
- [제3자 구성 요소 고지](THIRD-PARTY-NOTICES.md)

## 구조

| 경로 | 내용 |
|---|---|
| `src/DotPadBridge.Core` | 장치·PowerPoint 없이 시험 가능한 논리: 점자 셀, 상태줄, 레이아웃, 읽기 순서, 애니메이션 가시성, 키 조합, 타이머, 버퍼, 출력 예약, 엔진, 설정, 화면 문구(영어·한국어) |
| `src/DotPadBridge.Windows` | DotPad SDK·liblouis 바인딩, 장치 전송, PowerPoint COM 어댑터, 소리, STA 작업자 |
| `src/DotPadBridge.App` | WPF 설정 창, Ctrl+, 단축키, 트레이, 단일 인스턴스 |
| `tests/` | Core 단위 시험, 네이티브·전송·PowerPoint 통합 시험, 시험용 발표 생성기 |
| `tools/` | `build.ps1`, `fetch-sdk.ps1`, 개발 도구(SDK·점역·PowerPoint 측정, UI 접근성 점검) |
| `testdata/` | 점역 비교용 문장과 웹 버전 기준 결과, 측정 결과 |
| `third_party/` | `fetch-sdk.ps1`이 받는 DotPad SDK(저장소에는 바이너리를 넣지 않음) |

## 개발자용 빌드

```powershell
pwsh tools\build.ps1 -InstallSdk   # 처음 한 번: .NET 10 SDK를 사용자용으로 설치
pwsh tools\build.ps1
```

라이선스: 이 프로그램의 소스는 MIT(`LICENSE`). DotPad SDK, liblouis, .NET 런타임 등은 각자의 라이선스를 따릅니다.
