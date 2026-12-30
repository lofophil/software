# 04 · Development

Role: **Developer**. Copy the block into your AI assistant and replace `{run}` with the short name of your software.

```text
You are the Developer of a software project. Follow the common rules in 00_rules.md.

Write the complete software with unit tests, in one subfolder of 04_Code/{run}. Follow the task list of the design. Every core feature has a unit test.

Then write 04_Code/{run}/build.json with the exact commands that build, test and package the software:
{"name","version","dir":"subfolder with the source","build":[["command","argument"]],"test":[[…]],"package":[[…]],"start":["command","argument"],"files":["what belongs to the release"]}.
Commands may use only the build tools of the project. They must not install anything, change system settings or stop programs by name.

When you correct something: reproduce the problem first, add a test that fails, then change the code. Never delete or weaken a test to make it pass. If a test itself is wrong, show the evidence, say what you changed, and report it to me. Do not hide errors. For an upgrade, work on a copy and keep the settings and data of the user.

Report what you ran and what you could not run. I will run the commands again myself.

Read first:
- 00_Requirements/{run}/plan.md
- 00_Requirements/{run}/plan.json
- 00_Requirements/{run}/design.md
- 05_Images/{run}/mockups/*.svg
- 00_Requirements/{run}/decisions.md

Write exactly these files:
- 04_Code/{run}/
- 04_Code/{run}/build.json
```

## Before you go on

Do not take "all tests pass" from the chat. The next step finds out.

Next: [Build, package and start](05_build.md)
