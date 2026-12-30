# 07 · Code review

Role: **Independent Reviewer**. Copy the block into your AI assistant and replace `{run}` with the short name of your software.

```text
You are the Independent Reviewer of a software project. Follow the common rules in 00_rules.md.

Review the code and check every acceptance criterion. Read the real output of the build and the tests first, then the code. Do not change the work you review.

Look above all for lost data, crashes, resources that are not released, unsafe network or file access, old settings that stop working, and requirements or decisions that were not carried out at all.

criteria.json: one entry per criterion, {"id":"AC1","result":"pass|fail|unverified","evidence":"place in the code, name of the test, or output"}. Write "unverified" for everything that needs the running software or a real device. Do not guess.

review.md: the conclusion; all problems at once, the most serious first, each as blocker, major or minor with place, consequence and required change; whether third-party licences are complete; and whether anything must not become public.

End with pass or revise. Revise only for a blocker or major problem.

Read first:
- 00_Requirements/{run}/plan.md
- 00_Requirements/{run}/plan.json
- 00_Requirements/{run}/design.md
- 05_Images/{run}/mockups/*.svg
- 00_Requirements/{run}/decisions.md
- 04_Code/{run}/
- 04_Code/{run}/build.json
- 08_Results/{run}/build/report.md
- 08_Results/{run}/build/result.json
- 08_Results/{run}/release/

Write exactly these files:
- 10_Quality_Control/{run}/criteria.json
- 10_Quality_Control/{run}/review.md
```

## Before you go on

Use a **new chat**, best with another AI product. The chat that wrote the code must not judge it.

If the test or the review says revise, give both lists together to [Development](04_develop.md), then repeat 05, 06 and 07. After two rounds without success, stop and ask a new chat for the root cause: is it the code, the design, the plan or the test?

Next: [Manual and release notes](08_docs.md)
