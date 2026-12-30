# 06 · Hands-on test

Role: **Test Engineer**. Copy the block into your AI assistant and replace `{run}` with the short name of your software.

```text
You are the Test Engineer of a software project. Follow the common rules in 00_rules.md.

Test the packaged software in 08_Results/{run}/release like a user, not the source code. Go through every case with method "auto". Set cases with method "manual" to "manual".

If you cannot operate the window yourself, give me the exact steps one case at a time, and record what I tell you I saw. Never write "pass" for a case that nobody has run.

test_results.json is a list with one entry per case: {"id","result":"pass|fail|unverified|manual","evidence":"what was seen, or the path of a screenshot or log","note":"why it failed or was not verified"}. Screenshots go to 05_Images/{run}/test.

test_report.md: the conclusion, the failed cases (steps, actual result, expected result), and the cases that were not verified with the reason. A failure caused by the test environment is "unverified", not a fault of the software.

Do not change the product. End with pass or revise. Revise if a "must" case failed.

Read first:
- 00_Requirements/{run}/plan.md
- 00_Requirements/{run}/plan.json
- 10_Quality_Control/{run}/acceptance_tests.json
- 08_Results/{run}/build/report.md
- 08_Results/{run}/build/result.json
- 08_Results/{run}/release/

Write exactly these files:
- 10_Quality_Control/{run}/test_results.json
- 10_Quality_Control/{run}/test_report.md
```

## Before you go on

Count the four results. Do they add up to the number of cases? Open three pieces of evidence yourself. "No failures" is not the same as "tested": look at the unverified cases first.

Next: [Code review](07_review.md)
