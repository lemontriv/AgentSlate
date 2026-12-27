'use strict';
const english = new URLSearchParams(location.search).get('lang') === 'en';
function ui(ko, en) { return english ? en : ko; }

// Translate only the initial markup, before any project data is rendered.
if (english) {
  document.documentElement.lang = 'en';
  const labels = new Map(Object.entries({
    "프로젝트": "Project",
    "폴더 열기": "Open folder",
    "새로고침": "Refresh",
    "Git 작업 폴더에서 협업하기": "Collaborate in a Git worktree",
    "같은 작업 폴더를 쓰는 에이전트의 담당 파일과 요청을 한곳에서 확인하세요.": "See which agents own each file and handle requests in one place.",
    "Git 작업 폴더 열기": "Open Git worktree",
    "기존 Git 저장소의 최상위 폴더를 선택하세요.": "Select the root of an existing Git worktree.",
    "작업 현황판": "Task board",
    "Git 변경": "Git changes",
    "커밋 이력": "Commit history",
    "작업 검사": "Check task",
    "새 작업": "New task",
    "전체 작업 보기": "Show all tasks",
    "작업 파일 변경 내용": "Task file changes",
    "자동 개행": "Wrap lines",
    "닫기 · 요청함 보기": "Close · Show requests",
    "요청함 작업 선택": "Filter by task",
    "받은 요청": "Inbox",
    "보낸 요청": "Sent",
    "처리 완료": "Resolved",
    "요청 작성": "New request",
    "경로 검색": "Search paths",
    "변경 필터": "Change filter",
    "전체 변경": "All changes",
    "스테이징됨": "Staged",
    "작업 트리": "Worktree",
    "충돌": "Conflicts",
    "관련 작업": "Related tasks",
    "HEAD → 작업 트리": "HEAD → Worktree",
    "HEAD → 인덱스": "HEAD → Index",
    "인덱스 → 작업 트리": "Index → Worktree",
    "닫기": "Close",
    "확인": "OK"
}));
  const nodes = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  while (nodes.nextNode()) {
    const node = nodes.currentNode;
    const key = node.data.trim();
    if (labels.has(key)) node.data = node.data.replace(key, labels.get(key));
  }
  for (const element of document.querySelectorAll('[placeholder],[aria-label],[title]')) {
    for (const attr of ['placeholder','aria-label','title']) {
      const value = element.getAttribute(attr);
      if (labels.has(value)) element.setAttribute(attr, labels.get(value));
    }
  }
}

