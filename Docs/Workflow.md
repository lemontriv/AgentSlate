# 협업 절차

<a id="tasks"></a>
## 작업 범위와 배정

작업 범위는 수정 예정인 경로입니다. CL은 변경 파일을 담당 작업에 연결하는 이름입니다. 두 정보 모두 같은 설치본의 로컬 메타데이터입니다. Git의 브랜치, 인덱스, 스테이징 영역과 독립적으로 동작합니다.

1. `task begin Feature src/view.js`로 시작합니다. 반환된 `startHead`와 기존 변경을 확인합니다. 새 파일도 생성 전에 지정할 수 있습니다. 폴더는 `--path src`로 지정합니다.
2. `task progress Feature editing "화면 수정"`으로 목적을 기록합니다. 검증 단계는 `verifying`, `verified`, `ready`, 중단은 `blocked`입니다.
3. `task finish Feature src/view.js --strict`로 새 변경을 배정하고 `task check Feature --strict`로 검토합니다. `finish`로 파일을 커밋하거나 작업을 종료하지 않습니다. 검사 전용 경로는 `--inspect FILE`로 추가합니다.
4. 검증을 마치고 열린 요청을 정리한 뒤 `task close Feature --expected-head HEAD`로 작업과 배정을 종료합니다. GUI에서는 작업 검사 후 담당 세션에서 ‘작업 종료’를 선택합니다. 변경 파일과 Git 인덱스는 유지됩니다.

<a id="board"></a>
## 현황판

`task board`는 진행 상황과 대기 요청, 순환 대기 후보를 보여 줍니다. `task inbox NAME`으로 내 요청을 확인하고 `task find FILE --by-file`로 담당을 확인합니다. 다른 에이전트의 수정이 필요한 경우 `task request FROM TO FILE "필요한 변경"`을 사용합니다. 진행이 실제로 막힌 요청에만 `--wait`를 붙입니다.

[교착 자율 해소 절차](Agent.md#coordination)에 따라 참여 에이전트끼리 해결합니다. GUI는 같은 작업 트리의 현황판, 변경, Git 이력을 보여 줍니다. 다른 worktree나 복사한 설치본의 요청은 보이지 않습니다.

<a id="request-actions"></a>
## 요청 처리와 인계

- `task resolve ID`의 대상, 참여자, 권한과 최신 지문을 확인합니다. `fix`는 수신자가 직접 처리합니다. `prepare`는 발신자가 허용된 편집을 진행합니다.
- `allow`는 `canAct=true`인 담당자가 `task resolve ID allow --fingerprint HASH`로 일회용 키를 발급합니다. 키를 안전하게 전달하고 적용·검증한 뒤 열린 요청만 완료 처리합니다.
- 인계는 `task resolve ID handoff`로 먼저 확인합니다. 합의 후 미리보기 지문으로 `task resolve ID handoff --fingerprint HASH`를 실행합니다. 기존 변경을 검토했다면 `--accept-existing`, 다른 작업의 범위까지 해제하는 데 합의했다면 `--accept-others`를 추가합니다. 인계와 함께 닫힌 요청은 다시 처리하지 않습니다.
- 독립 인계는 `task handoff RECEIVER FILE --dry-run`으로 확인하고 `task handoff RECEIVER FILE --fingerprint HASH`로 적용합니다. 인계는 배정과 담당 범위만 변경합니다. 각 세션에서 `task check`를 다시 실행합니다.

<a id="rules"></a>
## 검토와 충돌 대응

| 검사 사유 | 대응 |
| --- | --- |
| `unassigned` | 직접 변경한 파일만 `task finish`로 배정합니다. |
| `preexisting`, `shared-scope`, `other-cl` | 기존 편집과 소유자를 확인하고 합의된 파일만 인계합니다. |
| `changed-since-review` | HEAD·인덱스·작업 파일의 차이를 다시 읽고 재검증합니다. |
| `git-head-changed` | 작업 시작 후 대상 파일의 Git 기준이 바뀌었습니다. 새 커밋과 현재 변경을 검토하고 필요하면 기존 작업을 정리한 뒤 새 범위로 시작합니다. |
| `git-conflict` | Git의 미병합 항목입니다. 담당자가 권한 범위에서 Git 충돌을 해결한 뒤 다시 검사합니다. |
| `stale-assignment` | 작업을 마쳤으면 종료합니다. 이전 경로의 빈 배정만 정리할 때는 `task clear-stale NAME FILE --dry-run`으로 확인합니다. |

검토 결과에 지문이 있으면 같은 전체 범위의 `task checkpoint NAME --fingerprint HASH`로 기록할 수 있습니다. 병합 충돌 또는 불완전한 결과는 완료 근거로 사용하지 않습니다. 지문이 바뀌면 재검토합니다. 저장된 검토 지문에서 미커밋 원문을 복구할 수 없습니다.

