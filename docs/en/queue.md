# Queue and Run Targets

## Run queue

Click "Start Queue" to run the queued projects in card order. Projects already completed today are skipped. Each card has its own task and run target, and you can drag cards to reorder them.

- **Auto-run**: choose when the queue starts by itself, for example after the app starts or after the computer has been idle for 15 minutes. It runs at most once a day and is set to "Never" by default.
- **Shutdown PC after all tasks done**: turns off the PC when the queue finishes. Off by default.
- **Tray icon**: closing the window minimizes the app to the tray, where you can show the window, start or stop the queue, or exit.
- **Start with Windows**: on by default; turn it off in "Settings".

## Child session

A child session is a separate desktop on the same PC, so scripts can run there while you keep using yours.

1. Open the "Child Session" page and click "Check Environment".
2. If the environment is not ready, click "One-Click Repair".
3. Once it passes, click "Connect".
4. Click "Show Preview" to see what is happening inside.

MAA uses an emulator. Every other project can run in a child session.

## Android emulators

The "Emulators" page detects MuMu Player and LDPlayer instances. Click "Scan & Refresh" after adding one. MAA can run on several instances in turn.

## Run reports

Each run can produce a report with screenshots that marks frozen screens, stalled logs, and errors. The "Reports" page keeps the last 7 days. You can turn reports off in "Settings".
