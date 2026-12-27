# AgentSlate CLI

<a id="guide"></a>
## 단계별 에이전트 안내

프로젝트 루트에서 `slate.ps1 --project $PWD.Path guide`로 시작합니다. 등록 전에도 실행할 수 있습니다. 이 명령은 안내만 출력하며 상태 조회나 작업 등록을 대신하지 않습니다.

- 공유 파일을 수정할 때 `guide edit`
- 빌드를 일시적으로 깨뜨리는 편집이나 공유 빌드 전에 `guide build`
- 요청이나 대기, 교착이 생겼을 때 `guide resolve`
- 변경 검토와 검증을 시작할 때 `guide finish`

한 작업에서 같은 안내는 다시 읽을 필요가 없습니다. 예외나 인계가 생기면 [상세 절차](Agent.md)에서 필요한 절을 확인합니다.

<a id="start"></a>
## 등록과 세션

PowerShell 7에서 AgentSlate 설치 폴더로 이동합니다. GUI는 `./slate.ps1 open $project`로 열 수 있습니다. `--lang ko` 또는 `--lang en`은 맨 앞에 둡니다.

```powershell
$project = 'C:\work\my-project'
./slate.ps1 register $project
$p = '--project', $project
./slate.ps1 @p status
./slate.ps1 help task
```

아래 명령 앞에는 `./slate.ps1 @p`를 붙입니다. `register`는 기존 Git 작업 트리 루트만 받습니다. 저장소 초기화, 다운로드, 신뢰 설정 변경은 수행하지 않습니다. 프로젝트당 한 번 등록하고 같은 설치본을 사용합니다.

별도 에이전트는 시작할 때 `$env:SLATE_SESSION_ID = [guid]::NewGuid().ToString()`으로 고유 세션을 지정하고 유지합니다. 이 값이 없으면 `CODEX_THREAD_ID`를 사용합니다. 둘 다 없으면 수동 세션을 공유합니다. 세션은 로컬 작업 담당을 구분하며 운영체제 접근 권한은 그대로 유지됩니다.

## Git 상태와 비교

| 명령 | 확인하는 내용 |
| --- | --- |
| `status [FILE...]` | 현재 브랜치와 HEAD, 경로별 Git 상태·배정·해시, 충돌 수 |
| `status --path src --exclude-path src/tmp --ext cs,js` | 선택한 경로와 확장자만 조회 |
| `diff [FILE...]` | HEAD와 작업 파일의 차이. 미추적 파일 포함 |
| `diff --staged [FILE...]` | HEAD에서 인덱스까지의 Git 패치 |
| `diff --unstaged [FILE...]` | 인덱스에서 추적 중인 작업 파일까지의 Git 패치 |
| `history [FILE] --limit 10` | HEAD에서 도달 가능한 커밋 ID·시각·작성자·제목. 기본 30개 |
| `explain FILE` | Git 추적 여부와 무시·필터 상태 |
| `review FILE... --save NAME` | 범위의 Git 기준 및 변경 지문 저장 |
| `status --since NAME` | 저장한 범위 안에서 달라진 파일과 인덱스 상태 |
| `diff --since NAME --json` | 기준 원문이 있는 경로의 비교 및 원문이 없는 경로의 안내 |

- HEAD는 전체 Git 커밋 ID입니다. 첫 커밋 전에는 `unborn`이며 detached HEAD의 `branch`는 null입니다. `--expected-head`는 전체 값이 정확히 일치할 때만 통과합니다.
- `files[].code`의 첫 글자는 인덱스, 둘째 글자는 작업 파일입니다. `.M`은 미스테이징, `M.`은 스테이징, `MM`은 양쪽 모두 변경, `??`는 미추적, `UU`는 병합 충돌입니다. 같은 경로를 삭제 스테이징한 뒤 다시 생성하면 `D?`입니다. 이름 변경은 삭제와 추가로 분리합니다. 충돌 여부는 `conflicted`로 확인합니다.
- 경로는 루트 기준으로 정확한 대소문자를 사용합니다. 일반 조회에서 `--` 뒤에 옵션처럼 보이는 경로를 넣을 수 있습니다. `--files-from LIST`는 UTF-8 파일 한 줄에 한 경로를 받습니다. `--path`는 반복할 수 있습니다. `--staged`와 `--unstaged`는 diff 바로 뒤에 쓰고 파일 경로만 추가합니다.
- 기본 비교에는 `--stat`, `--json`, `--structured`, `--ignore-format` 등 파일 형식별 옵션이 있습니다. `help diff`로 확인합니다. 기본 비교와 Git 패치는 줄바꿈, 필터, 바이너리 표현이 다를 수 있습니다.
- `review --all`은 전체 검토입니다. 저장명은 재사용하지 않습니다. 검토 기준에 미커밋 파일의 원문은 없습니다. 복구에는 Git과 별도의 백업이 필요합니다.

## 경로 필터

Git이 무시하는 미추적 파일은 제외합니다. 이미 추적한 파일은 Git 규칙대로 표시합니다. AgentSlate는 추가로 빌드 폴더, 대부분의 숨김 경로, 인증서·비밀 파일명, 링크와 하위 모듈 등을 제외합니다. 전체 상태와 커밋 대상은 Git에서 직접 확인합니다.

루트 `.slateignore`는 한 줄 한 패턴이며 `#` 주석, `!` 재포함, `*`·`?` 와일드카드, 끝의 `/`로 폴더를 지원합니다. 마지막 일치 규칙을 사용합니다. 예를 들어 `cache/`, `*.tmp`를 각각 한 줄에 둡니다. 미추적 `.agents/`는 명시적인 `!.agents/`로 허용합니다. Git이 무시한 파일이나 보호 경로를 이 규칙으로 허용할 수 없습니다.

<a id="cl"></a>
## 작업과 배정

- `task begin NAME FILE...`, `task extend NAME FILE...`, `task resume NAME`, `task list`, `task board`
- `task find FILE... --by-file`, `task inbox NAME`, `task resolve ID`
- `task review NAME FILE...`, `task finish NAME FILE... --strict`, `task check NAME --strict`
- `task close NAME --expected-head HEAD`로 담당 작업을 종료합니다. 열린 요청이 남아 있으면 먼저 처리합니다.
- `cl list`, `cl show NAME`, `cl check NAME FILE...`로 로컬 배정을 확인합니다. `cl claim NAME --create FILE...`으로 그룹과 배정을 만들 수 있습니다. 작업 중인 그룹은 `task close`로 정리합니다.

[배정과 인계](Workflow.md) · [순환 대기 해소](Agent.md#coordination)

<a id="build"></a>
## 공유 빌드

같은 설치본과 Git 작업 트리를 공유하는 각 세션에 고유한 `SLATE_SESSION_ID` 또는 `CODEX_THREAD_ID`가 필요합니다. 활성 작업의 담당 세션에서 실행합니다.

| 명령 | 동작 |
|---|---|
| `task build NAME hold "호출부 변경 중"` | 빌드 시작을 보류합니다. 반복하면 사유가 갱신됩니다. 여러 작업이 동시에 보류할 수 있습니다. |
| `task build NAME clear` | 내 작업의 보류만 해제합니다. |
| `task board` | `canBuild`와 각 작업의 `build` 상태, 사유, 보고 시각을 확인합니다. 미보고 작업은 차단하지 않습니다. |
| `task build NAME start` | 본인 포함 모든 보류와 실행 여부를 한 번에 확인하고 빌드 한 건을 예약합니다. 실행 중에는 새 보류도 거절합니다. |
| `task build NAME finish` | 빌드 종료를 기록해 예약을 해제합니다. 검증 성공을 의미하지 않습니다. |

현황판 조회 후 상태가 바뀔 수 있으므로 반드시 `start` 성공을 확인합니다. AgentSlate는 빌드 프로세스를 실행하거나 파일 쓰기를 차단하지 않습니다. 진행 보고와 보류는 독립적이며 해제 전에는 `task close`가 거절됩니다. 세션이 사라지면 빌드 종료 또는 코드 안정화를 확인하고 일반 창 현황판에서 사용자 직접 처리로 해제합니다.

<a id="optimistic"></a>
## 낙관적 편집

담당 세션은 공유 가능한 파일에 `task begin NAME --allow-optimistic FILE` 또는 `optimistic policy NAME FILE allow-optimistic`을 사용할 수 있습니다. 다른 정책은 `exclusive`와 `key-required`입니다. `optimistic default FOLDER allow-text`로 새 작업의 기본 공유 범위를 지정합니다.

1. `optimistic prepare FILE`로 준비본과 기준본을 받습니다. `edit prepare FILE`도 같은 절차입니다. 여러 파일은 `optimistic prepare --files FILE...`로 각각 검사합니다.
2. 반환된 `prepared` 파일만 편집합니다. `baseline`은 유지합니다.
3. `optimistic apply FILE --from PREPARED`로 적용하고 원본과 검증 결과를 확인합니다. 대상의 Git 기준, 인덱스나 담당이 바뀌면 새로 준비합니다. 원본 작업 파일만 바뀐 경우 겹치지 않는 줄은 병합할 수 있습니다.
4. 키가 필요하면 담당자가 `optimistic allow NAME FILE`로 발급합니다. 키는 15분간 유효합니다. 준비와 적용에서 각각 마지막에 `--key-stdin`을 넣고 표준 입력으로 전달합니다. 명령줄·요청·로그에 키를 넣지 않습니다. 취소는 `optimistic revoke NAME FILE`입니다.

## 자동화

기본 상태와 작업 응답은 JSON입니다. `--compact`는 짧은 텍스트, `--compact --json`은 간소화한 JSON입니다. `--error-json`으로 오류를 표준 오류에 구조화해 출력합니다. `--quiet`은 정상 출력을 줄입니다. `stats --since 7d`는 로컬 사용 기록을 요약합니다.

| 종료 코드 | 의미 |
| --- | --- |
| 0 | 명령 완료. 일반 검사는 응답의 충돌·누락·잘림 여부도 확인 |
| 1 | 인수·권한·Git·상태 오류 등 |
| 2 | 일부 파일이 잠겨 상태 조회 불완전 |
| 3 | 엄격 검사에서 충돌 또는 일괄 준비 중 일부 실패 |
| 5 | 파일 교체 결과 수동 확인 필요. [대응 방법](Recovery.md) 확인 |

