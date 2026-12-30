# 05 · Build, package and start

Role: **you and your computer, not the AI**. The commands run by fixed rules, and their real output goes back to the AI. This is where "it works" becomes evidence.

## What to do

1. Read the commands in `04_Code/{run}/build.json`. Do not run anything that installs software, changes the system or that you do not understand; ask in a new chat what it does.
2. Open a terminal in the source folder and run the commands of `build`, `test` and `package`, in this order. Stop at the first one that fails.
3. Copy the finished files to `08_Results/{run}/release/`.
4. Copy the release to an **empty folder outside the project** and start it there. Does the window or the program appear? Close it. Does it end normally?
5. Save the complete output in `08_Results/{run}/build/report.md`, with the date and the exit code of every command. In PowerShell `$LASTEXITCODE` shows the exit code, in bash `echo $?`. An exit code other than 0 is a failure, whatever the text says.
6. Write `08_Results/{run}/build/result.json`:

```json
{"version": "1.0.0", "ok": true, "commands": [{"command": "", "exit_code": 0}], "tests": {"passed": 0, "failed": 0, "skipped": 0}, "starts_in_empty_folder": true}
```

Fill in what you saw. Do not let the AI fill it in from memory.

## If it fails

Give the complete output, not a summary, to [Development](04_develop.md) and repeat this step. After four failures in a row, ask a new chat for the root cause before more code is changed.

## Before you go on

Does the version in the release match the plan? Are there tests that were skipped, and do you know why?

Next: [Hands-on test](06_test.md) and [Code review](07_review.md). They can run at the same time.
