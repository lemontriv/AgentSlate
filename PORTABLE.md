# AgentSlate portable

Copyright (C) 2026 lemontriv · GPL-3.0-only

Keep `app/`, `slate.ps1`, `PORTABLE.md`, [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) together in a writable Windows x64 folder outside the project. Install Git for Windows on PATH, .NET 11 Windows Desktop Runtime x64, PowerShell 7 and Edge WebView2 Runtime. Use a trusted Git worktree root.

```powershell
$project = 'C:\work\my-project'
./slate.ps1 --lang en register $project
./slate.ps1 --lang en open $project
./slate.ps1 --lang en --project $project status
```

Close AgentSlate before replacing these five entries when upgrading. Preserve the private `data/` folder. Git manages commits and recovery. AgentSlate does not synchronize separate installations.

AgentSlate is licensed under GNU GPL version 3 only (`GPL-3.0-only`) and comes without warranty to the extent permitted by law. This folder contains binaries. When redistributing them, provide the corresponding source as required by section 6 of the GPL. Third-party components retain their own terms.

## 한국어

쓰기 가능한 별도 폴더에 위 다섯 항목을 함께 둡니다. 프로젝트와 설치 폴더는 서로 포함할 수 없습니다. 위 예시에서 `--lang en`을 생략하면 한국어로 실행됩니다. 프로젝트 최상위 폴더를 등록한 다음 같은 설치본으로 작업합니다.

업데이트 시 모든 AgentSlate 세션을 닫고 위 다섯 항목만 교체합니다. 개인 경로, 요청, 배정, 검토 정보 등이 있는 `data/`는 유지하고 배포하지 않습니다. 이전 버전의 로컬 이력은 별도로 보존합니다. 커밋과 복구는 Git에서 진행합니다.

AgentSlate에는 GNU GPL 버전 3만 적용하며 법이 허용하는 범위에서 보증을 제공하지 않습니다. 실행 파일을 재배포할 때는 GPL 제6조에 따라 해당 버전의 소스 코드를 제공해야 합니다. 제3자 구성 요소에는 각자의 라이선스가 적용됩니다.

