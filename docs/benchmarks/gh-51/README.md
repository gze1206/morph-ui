# GH-51 측정 증거

`verifyGh51Registration(planBytes, freeze, start)`는 계획의 원본 바이트에서 SHA-256을 계산하고 전달받은 계획 ID, 고정 커밋의 계획 링크, PR 댓글 링크 및 UTC 등록·시작 순서가 서로 맞는지 검사한다. `freeze`에는 `planId`, `commit`, `planUrl`, `recordUrl`, `timestamp`를, `start`에는 `planId`와 `timestamp`를 전달한다. 계획 파일과 원시 표본을 만들거나 등록하는 기능은 아직 없다.

이 함수는 전달된 메타데이터의 형식과 일관성만 검사한다. GitHub의 댓글 원본, 실제 생성 시각과 고정 커밋의 파일 바이트를 가져오거나 진위를 확인하지 않으므로 검토자가 해당 원본과 비교해야 한다. 측정 계약의 나머지 사전 등록 항목과 실행 기록 검증도 후속 작업이다.

계획 ID는 고정 커밋의 blob 바이트로 계산한다. 이 디렉터리의 JSON 파일은 checkout에서도 LF를 유지한다. `verifyGh51Registration`은 기존 `verifyEvidence`보다 엄격한 UTC·링크 형식을 요구한다.
