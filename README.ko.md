# AgentSlate

[English](README.md) · [v1.0.0 릴리스 노트](CHANGELOG.md) · [포터블 설치](PORTABLE.md)

AgentSlate는 여러 **AI 코딩 에이전트**가 하나의 **로컬 Git 작업 트리**에서 협업하도록 돕는 Windows용 보조 도구입니다. AgentSlate 개발에도 AI를 활용했습니다.

**두 에이전트가 같은 파일을 고쳐야 한다면 누가 편집할까요?** 두 CLI 세션에서 진행한 작업을 30초로 재구성했습니다. QA는 UI에 빈 검색어 처리 수정을 요청하고 테스트를 작성합니다. UI가 빌드 보류를 해제하면 QA가 빌드를 예약하고 테스트를 실행합니다.

![QA가 panel.js를 편집 중인 UI에 수정을 요청하고, 빌드 보류 해제 후 예약을 재시도해 두 테스트를 통과하는 과정](Docs/images/coordination.gif)

에이전트는 파일별 담당자를 확인하고, 변경이나 인계를 요청하고, 빌드 시점을 조율할 수 있습니다. 현황판은 서로 기다리는 작업을 찾아 어떤 요청부터 처리하면 되는지 안내합니다. 변경 화면에서는 스테이징 전후를 비교하고 Git 커밋 이력을 볼 수 있습니다.

Git이 이력과 스테이징, 커밋, 브랜치, 복구를 담당합니다. AgentSlate는 로컬 Git 정보를 조회합니다. 준비본을 적용하면 해당 작업 파일이 바뀌며, 작업을 닫으면 담당 배정이 풀립니다. AgentSlate가 Git 저장소를 초기화하거나 커밋·동기화를 수행하는 일은 없습니다.

## 사용 예시 · 검색 기능을 함께 수정하기

예제 프로젝트 **Orchard**에서 **Search API**가 검색 결과 수 제한을 추가했습니다. **Search UI**는 호출부를 고치는 동안 빌드를 보류합니다. **QA**는 검색창을 비우면 결과 목록도 지워 달라고 요청합니다. 두 요청 모두 같은 파일을 가리키므로 UI 담당자가 한 번에 처리할 수 있습니다.

![세 에이전트의 진행 상황과 panel.ts에 대한 요청 두 건, 빌드 보류 사유를 보여 주는 작업 현황판](Docs/images/board-ko.png)

### QA는 언제 빌드할 수 있나요?

```mermaid
sequenceDiagram
    participant UI as Search UI
    participant S as AgentSlate
    participant QA as QA
    UI->>S: hold · 검색 함수 호출부 수정 중
    QA->>S: start
    S-->>QA: Search UI가 보류 중이라 거절
    Note over UI: panel.ts 수정 및 검토
    UI->>S: clear
    QA->>S: start 재시도
    S-->>QA: 빌드 예약 성공
    Note over QA: 프로젝트 빌드 실행
    QA->>S: 프로세스 종료 후 finish
```

각 에이전트는 `task build NAME` 뒤에 그림의 동작을 붙여 실행합니다. QA는 `start`가 성공해야 실제 빌드를 시작하고, 빌드가 실패해도 `finish`로 예약을 해제합니다. 명령은 `./slate.ps1 guide build`로 확인할 수 있습니다.

<details>
<summary>두 요청이 반영된 Git 변경 화면 보기</summary>

**Git 변경**에서 `src/search/panel.ts`를 선택합니다. **HEAD → 작업 트리**에는 두 요청의 결과가 함께 표시됩니다. 다른 탭에서는 스테이징한 변경과 아직 스테이징하지 않은 변경을 나눠 볼 수 있습니다.

![검색창이 비면 결과를 지우고 입력이 끝나면 최대 20건을 검색하도록 바뀐 코드](Docs/images/diff-ko.png)

</details>

## Git worktree와 AgentSlate는 언제 쓰나요?

| 작업 상황 | 추천 구성 |
| --- | --- |
| 기능이 독립적이고 각자 테스트하거나 스테이징해야 할 때 | 에이전트마다 [Git worktree](https://git-scm.com/docs/git-worktree)를 만들어 작업 파일, HEAD, 인덱스를 분리합니다. |
| 서로의 미커밋 변경이 바로 필요하거나 실행 중인 에디터 하나에서 함께 검증할 때 | 같은 작업 트리에서 AgentSlate로 파일 담당자, 변경 요청, 인계를 관리합니다. |

예를 들어 한 에이전트가 API를 바꾸고 다른 에이전트가 호출부를 수정한다면, 같은 작업 트리에서는 첫 커밋 전에도 새 API로 테스트할 수 있습니다. 둘 다 같은 파일을 수정해야 할 때는 담당자를 찾아 변경을 요청하고 현황판에서 답변을 확인할 수 있습니다.

대신 인덱스와 작업 파일을 공유하므로 다른 에이전트의 미완성 변경이 빌드에 포함될 수 있습니다. AgentSlate의 배정은 협업 규칙이며 직접 파일을 쓰거나 Git 명령을 실행하는 일을 차단하지 않습니다. 기능별로 worktree를 나누고 각 worktree 안에서 여러 에이전트가 AgentSlate를 함께 써도 됩니다. 현황판은 worktree마다 분리됩니다.

## 설치와 실행

앱 이름은 AgentSlate입니다. 기존 명령과 호환되도록 실행 스크립트와 실행 파일 이름은 `slate.ps1`과 `Slate.exe`를 유지합니다.

Windows x64, PATH에 등록된 Git for Windows, PowerShell 7, [지정된 .NET SDK](src/global.json)와 Windows Desktop 런타임, GUI용 Edge WebView2 Runtime이 필요합니다. 설치 폴더와 프로젝트 폴더는 서로 포함되지 않게 둡니다. 신뢰하는 Git 작업 트리의 최상위 폴더를 선택합니다.

```powershell
./build.ps1
$project = 'C:\work\my-project'
./slate.ps1 register $project
./slate.ps1 open $project
```

기본 언어는 한국어입니다. GUI에서 언어를 바꾸거나 CLI 맨 앞에 `--lang en`을 지정합니다. 셸 전체에 적용하려면 `$env:SLATE_LANG = 'en'`을 사용합니다. 이동용 폴더는 `./build.ps1 -Portable`로 만듭니다.

## 대상 프로젝트에 에이전트 지침 등록하기

모든 에이전트가 같은 AgentSlate 설치본을 사용하도록 하고, 위의 `register`를 작업 트리마다 한 번 실행합니다. 이 명령은 로컬에 프로젝트 경로를 기록합니다. 프로젝트 지침을 작성하거나 에이전트가 자동으로 AgentSlate를 사용하게 하지는 않습니다. CLI와 GUI를 직접 사용할 때는 지침 파일이 없어도 됩니다.

`AGENTS.md`를 읽는 에이전트라면 **수정할 프로젝트의 최상위 폴더**에 있는 `AGENTS.md`에 아래 내용을 추가하세요. 파일이 없으면 새로 만듭니다. 다른 방식으로 지침을 읽는 에이전트라면 해당 프로젝트 지침에 같은 규칙을 넣으세요. 예시 실행 경로를 실제 설치 경로로 바꾼 뒤 각 에이전트가 새 세션을 시작하거나 지침을 다시 읽게 합니다.

```markdown
## AgentSlate
편집·빌드 전 작업당 한 번 프로젝트 루트에서 실행합니다(PowerShell 7). 안내에 따라 guide를 후속 AgentSlate 명령으로 바꿉니다.
`& 'C:\Tools\AgentSlate\slate.ps1' --project $PWD.Path guide`
```

작업마다 필요한 안내만 읽습니다. 공유 편집은 `guide edit`, 빌드나 빌드가 깨지는 수정은 `guide build`, 요청과 대기는 `guide resolve`, 마감은 `guide finish`입니다. Git 명령은 직접 실행합니다. 안내는 등록 전에도 볼 수 있고 프로젝트 상태를 조회하지 않습니다.

빌드 조율은 같은 현황판을 쓰는 에이전트들이 위 지침을 따를 때 적용됩니다. IDE나 셸에서 직접 실행하는 빌드는 차단하지 않습니다. 보류와 빌드 등록은 자동 만료되지 않습니다. 세션이 끊기면 편집이나 빌드가 실제로 끝났는지 확인한 뒤 현황판에서 해제하세요.

각 에이전트 세션에서 프로젝트 루트로 이동해 아래 두 명령을 실행하고 프로젝트 경로와 현황판이 같은지 확인합니다. `SLATE_SESSION_ID`가 있으면 `CODEX_THREAD_ID`보다 우선합니다. 셸이 바뀌어도 작업 중에는 같은 값을 유지하고, `AGENTS.md`에 공용 ID를 적지 마세요.

```powershell
& 'C:\Tools\AgentSlate\slate.ps1' --project $PWD.Path status --summary
& 'C:\Tools\AgentSlate\slate.ps1' --project $PWD.Path task board
```

## 첫 작업

설치 폴더에서 실행하고 예시 파일명을 프로젝트에 맞춰 바꿉니다. Codex 대화 ID가 있으면 그대로 사용합니다. 별도 에이전트는 세션별로 한 번 생성한 UUID를 유지합니다.

```powershell
if (!$env:SLATE_SESSION_ID -and !$env:CODEX_THREAD_ID) {
    $env:SLATE_SESSION_ID = [guid]::NewGuid().ToString()  # 작업이 끝날 때까지 같은 ID를 사용합니다.
}
$p = '--project', $project
./slate.ps1 @p status
./slate.ps1 @p task begin Docs README.md
./slate.ps1 @p task board
# 프로젝트 파일을 편집한 뒤 확인합니다.
./slate.ps1 @p diff README.md
./slate.ps1 @p task finish Docs README.md --strict
./slate.ps1 @p task check Docs --strict
```

`diff --staged`로 인덱스를, `diff --unstaged`로 추적 파일의 남은 변경을 확인합니다. 미추적 파일은 기본 `diff`에서 검토합니다. `history --limit 10`은 Git 커밋을 표시합니다. 충돌과 열린 요청을 처리하고 검증한 뒤 필요한 Git 작업을 별도로 진행합니다. 최종 HEAD를 확인하고 `task close Docs --expected-head 전체커밋ID`로 배정을 정리합니다. 첫 커밋 전에는 `unborn`을 사용합니다.

AgentSlate에는 파일 필터가 있어 전체 변경은 Git에서도 확인합니다. 경로·요청·검토 지문 등은 `data/git/`에, 편집 준비본은 TEMP에 보관합니다. 이전 버전의 로컬 이력은 자동으로 가져오거나 지우지 않습니다.

[에이전트 지침](Docs/Agent.md) · [CLI](Docs/CLI.md) · [협업 절차](Docs/Workflow.md) · [데이터와 이전](Docs/Recovery.md) · [검증](Docs/Verification.md) · [포터블](PORTABLE.md) · [제3자 고지](THIRD_PARTY_NOTICES.md)

## 기여 안내

보안 문제는 공개 이슈에 올리지 말고 [비공개 제보 절차](SECURITY.md#ko)를 따라 주세요.

AgentSlate는 개인이 독립적으로 개발하는 프로젝트입니다. [GitHub Issues](https://github.com/lemontriv/AgentSlate/issues)를 통한 버그 제보, 피드백, 기능 제안을 환영합니다. 글을 올릴 때는 민감한 정보를 제외해 주세요.

현재 외부 코드 기여와 풀 리퀘스트는 받지 않습니다. AgentSlate에 관심을 가져주셔서 감사합니다!

## 라이선스

Copyright (C) 2026 [lemontriv](https://github.com/lemontriv)

AgentSlate는 [GNU 일반 공중 사용 허가서 버전 3](LICENSE)만 적용하는 자유 소프트웨어입니다(`GPL-3.0-only`). 이 조건에 따라 사용·수정·재배포할 수 있으며, 법이 허용하는 범위에서 보증을 제공하지 않습니다. [제3자 구성 요소](THIRD_PARTY_NOTICES.md)에는 각각의 라이선스가 적용됩니다.

기업도 GPL 조건에 따라 AgentSlate를 사용할 수 있습니다. 별도 상업용 라이선스나 기타 문의는 [hananone47@gmail.com](mailto:hananone47@gmail.com)으로 연락해 주세요.

