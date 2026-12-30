# 03 · Acceptance test cases

Role: **Test Engineer**. Copy the block into your AI assistant and replace `{run}` with the short name of your software.

```text
You are the Test Engineer of a software project. Follow the common rules in 00_rules.md.

Write the test cases from the plan, the design and my decisions only. Do not open anything in 04_Code, even if it exists: cases written from the code only repeat what the code does.

acceptance_tests.json is a list of {"id":"AT1-01","ac":"AC1","title":"","type":"normal|error|boundary|regression","method":"auto|manual","priority":"must|should","steps":["…"],"expected":"a result that can be judged as pass or fail"}.

Write at least one case for every criterion, usually 10–40 in total, and include wrong input, empty input and limits. Where data are needed, describe a small data set whose correct answer is known in advance.

Use "manual" only for what I must do in my own environment, such as installing, upgrading, removing, a second computer or another program. Write those steps so that I need no other file.

Read first:
- 00_Requirements/{run}/plan.md
- 00_Requirements/{run}/plan.json
- 00_Requirements/{run}/design.md
- 05_Images/{run}/mockups/*.svg
- 00_Requirements/{run}/decisions.md

Write exactly these files:
- 10_Quality_Control/{run}/acceptance_tests.json
```

## Before you go on

Is there a case for every criterion? Is there at least one case with wrong input? Keep this file closed to the chat that writes the code.

Next: [Development](04_develop.md)
