# 공개판 검증

Windows x64, Git for Windows, PowerShell 7, [빌드 환경](../README.md#build), Node.js 24와 WebView2 Runtime을 준비합니다. 별도 테스트용 설치본과 임시 프로젝트를 사용합니다. 테스트 사용자에게 쓰기가 허용된 TEMP와 로컬 GUI 실행 환경이 필요합니다.

## 전체 회귀

저장소 루트의 PowerShell에서 실행합니다. 아래 명령은 로컬 빌드와 독립 검사만 수행합니다.

```powershell
$ErrorActionPreference = 'Stop'
./build.ps1
if ((Get-FileHash ./THIRD_PARTY_NOTICES.md).Hash -ne (Get-FileHash ./app/THIRD_PARTY_NOTICES.md).Hash) {
    throw 'WebView2 notice mismatch'
}
node --test tests/test-git.mjs tests/test-coordination.mjs tests/test-editing.mjs tests/test-public-regression.mjs
if ($LASTEXITCODE) { throw 'CLI regression' }
node --test tests/test-board-ui.mjs
if ($LASTEXITCODE) { throw 'WebView2 regression' }
foreach ($test in Get-ChildItem ./tests/test*.ps1 -File) {
    pwsh -NoProfile -File $test.FullName
    if ($LASTEXITCODE) { throw "$($test.Name) failed" }
}
```

| 검사 | 주요 확인 사항 |
| --- | --- |
| `test-guide.ps1` | 한·영 단계별 안내, 미등록 프로젝트에서 조회, 잘못된 주제 거부 |
| `test-git.mjs` | 기존 Git 루트, 첫 커밋 전, 이력, 인덱스 보존, 부분 스테이징, 삭제·재생성, 무시 경로, 실제 병합 충돌, 연결 worktree, detached HEAD, 교착, 일회용 키, 이전 데이터 격리 |
| `test-coordination.mjs` | 이름 변경, 다중 인계, 지문, 중첩 대기, 빌드 보류와 동시 시작 경쟁 |
| `test-editing.mjs` | 줄 병합, 동시 쓰기, 형식 검증, 배정 정책, 외부 커밋 |
| `test-public-regression.mjs` | 검토 범위, 요청 권한, 만료 및 재사용, 편집 충돌, 임시 파일 정리 |
| `test-board-ui.mjs` | 실제 WebView2의 한국어·영어 현황판과 작업 생성·검사·종료, 변경 비교, 이력, 요청 처리, 빌드 보류 해제 |
| `test-session.ps1` · `test-task-flow.ps1` | PowerShell 실행기, 담당 세션, 상호 대기 해소 |
| `test-language.ps1` · `test-edit-isolation.ps1` | 언어 선택과 편집본 격리 |
| `test-windows-io.ps1` | 잠긴 파일, 교체 재시도, 편집본 정리 |
| `test-portable.ps1` | 제품명·버전, 배포 목록과 개인 데이터 분리, 업데이트 시 작업·인덱스·작업 파일 유지 |

Git 연동 검사는 테스트 전용 임시 저장소에서만 커밋과 병합을 만듭니다. WebView2 검사는 테스트용 앱에 한해 로컬 디버깅 포트를 사용합니다. 원본 설치나 실제 작업 프로젝트를 테스트 대상으로 삼지 않습니다. 배포는 별도 [포터블 빌드](../PORTABLE.md)로 확인합니다.

## 실행 정책

WebView2 테스트는 프로젝트 경로와 현황판 표시, 문서 로드 완료를 확인한 뒤 조작을 시작합니다. 첫 탐색으로 실행 컨텍스트가 교체되는 동안에는 준비 상태만 다시 조회하며, 버튼 클릭과 변경 요청은 자동 재시도하지 않습니다.

GitHub Actions의 Windows 실행기는 GUI 검사 전용 빌드를 임시 폴더에 만듭니다. WebView2가 관리자 권한으로 실행될 때 환경 변수로 지정한 옵션을 무시할 수 있어 이 빌드에서만 `SLATE_WEBVIEW_TEST`를 정의하고 API로 임시 디버깅 포트를 지정합니다. 일반 빌드와 포터블에는 이 코드가 포함되지 않습니다. GUI 검사 전용 빌드는 배포하지 않습니다.

스크립트 표시와 실행 정책을 유지합니다. 실행이 차단되면 원본 차단을 해제하거나 정책을 우회하지 않습니다. 조직이 서명본을 요구하면 승인된 스크립트, 독립적인 경로의 SHA256 목록, 게시자 확인 정보를 대조합니다. 자료가 없으면 독립 테스트로 동작을 검증하고 차단된 스크립트는 통과 수에 포함하지 않습니다.

이전 자체 이력 저장·제출·복구에 의존하던 검사는 이 공개판 회귀 대상에서 빠졌습니다. 검증 결과는 실행한 공개판 시나리오 기준으로 집계합니다.

