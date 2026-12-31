# AIDock

**AI 사용량 위젯**

바탕화면에 작은 창을 띄워 AI 사용량과 Claude Code 작업 상태를 보여주는 프로그램입니다.

- Claude Code, Codex의 한도 사용률과 초기화 시각 표시
- 여러 터미널에서 돌리는 Claude Code 작업 상태 표시와 알림 (작업 중 / 승인 대기 / 완료)
- 최근 프로젝트를 Claude Code로 바로 열기
- 터미널을 닫은 지난 대화도 골라서 이어서 열기 (이름·폴더·대화 내용 검색)

## 유의사항

- `publish.ps1`: 배포용 exe 생성 스크립트
- 개발자는 .NET 10 SDK 설치 필요 (Runtime만으로는 exe를 만들 수 없음)
- `AIDock.exe`만 사용하는 사람은 .NET을 설치하지 않아도 됨

## 수정해서 exe 만들기 (Windows 64비트)

1. [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)(Windows x64)를 설치합니다.

2. 소스를 받습니다.

   ```
   git clone https://github.com/jwaminkim/AIDock.git
   cd AIDock
   ```

3. 코드를 고친 뒤 테스트를 실행합니다.

   ```
   dotnet test AIDock.slnx
   ```

4. 실행 중인 AIDock을 트레이 메뉴의 [종료]로 끄고 exe를 만듭니다. 처음에는 패키지를 내려받으므로 인터넷 연결이 필요합니다.

   ```
   powershell -ExecutionPolicy Bypass -File .\publish.ps1
   ```

5. `publish\AIDock.exe`가 만들어집니다.

## 폴더 구성

| 폴더 | 내용 |
|---|---|
| `src/AIDock.App` | 위젯, 설정 창, 트레이 아이콘 |
| `src/AIDock.Core` | 사용 기록과 작업 상태 읽기 |
| `src/AIDock.ClaudeBridge` | Claude Code에서 한도 값을 받는 보조 프로그램 |
| `tests/AIDock.Core.Tests` | 테스트 |
