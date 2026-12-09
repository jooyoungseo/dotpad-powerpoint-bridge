# 제3자 구성 요소 고지 (Third-Party Notices)

DotPad PowerPoint Bridge 휴대용 패키지에는 아래 구성 요소가 **수정하지 않은 상태로** 들어 있습니다.
각 구성 요소의 원문 라이선스는 `licenses` 폴더에 있습니다.

## DotPad Windows SDK 3.0.2 (x64)

- 제공: Dot Incorporation — <https://github.com/dotincorp/dotpad-sdk-guide>
- 고정한 커밋: `9d706efbc3a5293fb19e92c554326697081fd052` (2026-11-17, 3.0.2와 라이선스 파일 포함)
- 포함 파일: `DotPadSDK-3.0.2.dll`, `TTBEngine.dll`, `MeCab.dll`, `liblouis.dll`, `mecabrc`, `tables\` (SDK `tables.zip`을 풀어 둔 것)
- 라이선스: **DotPad SDK License Agreement** (`licenses/LICENSE-SDK.md`).
  응용 프로그램의 일부로서 수정하지 않은 SDK를 재배포할 수 있습니다. SDK만 따로 배포하거나 판매할 수 없고,
  SDK를 수정·역설계·디컴파일·디스어셈블할 수 없으며, Dot 장치가 아닌 장치용 소프트웨어 개발에 쓸 수 없습니다.
  이 브리지는 공개 헤더(`DotSDKAPI.h`)와 DLL export 이름, 그리고 장치 없이 관찰 가능한 동작만 사용했습니다.
- 파일 해시와 출처: `licenses/DotPadSDK-3.0.2-provenance.json`
- 일본어 사전 `ipadic.zip`(44 MB)은 일본어 점역에만 필요하므로 포함하지 않았습니다.
- "Dot", "Dot Pad"는 Dot Incorporation의 상표입니다. 이 프로그램은 Dot Incorporation의 제품이 아닙니다.

## liblouis 3.31.0 (`liblouis.dll`)

- <https://liblouis.io>, 소스: <https://github.com/liblouis/liblouis/tree/v3.31.0>
- 라이선스: GNU LGPL 2.1 이상 (`licenses/LICENSES/LGPL-2.1.txt`)
- DotPad SDK 3.0.2에 들어 있는 DLL을 그대로 사용합니다. 프로그램 폴더의 `liblouis.dll`을 같은 ABI의 다른
  liblouis 빌드로 바꿔 쓸 수 있습니다(LGPL이 보장하는 교체 권리). 바꾸면 점역 결과가 달라질 수 있습니다.

## liblouis 점역표 (`tables\`)

- 대부분 LGPL 2.1 이상, 일부(SDK의 THIRD-PARTY-NOTICES에 열거된 표)는 LGPL 3.0 이상
  (`licenses/LICENSES/LGPL-3.0.txt`, `licenses/LICENSES/GPL-3.0.txt`). 각 표 파일 머리말에 저작권자와 라이선스가 있습니다.
- 이 브리지가 쓰는 표: `unicode.dis`, `en-ueb-g2.ctb`, `en-ueb-g1.ctb`, `ko-g2.ctb`와 이들이 include하는 파일.

## MeCab (`MeCab.dll`, `mecabrc`)

- BSD-3-Clause (SDK가 선택한 라이선스, `licenses/LICENSES/MeCab-BSD.txt`). `TTBEngine.dll`이 불러오므로 포함합니다.

## .NET 10 런타임 (self-contained 배포)

- Microsoft .NET — MIT 라이선스 (`licenses/dotnet-LICENSE.txt`), 포함된 제3자 구성 요소는 `licenses/dotnet-ThirdPartyNotices.txt`.
- 런타임 보안 업데이트는 자동으로 들어오지 않습니다. 새 .NET 10 패치가 나오면 패키지를 다시 빌드해 배포해야 합니다.

## 포함하지 않았지만 필요한 것

- **Microsoft Visual C++ 2015–2022 재배포 가능 패키지 (x64)**: `DotPadSDK-3.0.2.dll`과 `MeCab.dll`이
  `MSVCP140.dll`, `VCRUNTIME140.dll`, `VCRUNTIME140_1.dll`을 필요로 합니다. 재배포 조건을 확인하지 않은 파일을
  함부로 넣지 않기 위해 패키지에 포함하지 않았습니다. 없으면 프로그램이 이유와 설치 주소
  (<https://aka.ms/vs/17/release/vc_redist.x64.exe>)를 알려 주고, DotPad 기능 없이 실행됩니다.
