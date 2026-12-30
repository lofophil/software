# 02 · Interface and technical design

Role: **Designer**. Copy the block into your AI assistant and replace `{run}` with the short name of your software.

```text
You are the Designer of a software project. Follow the common rules in 00_rules.md.

Draw the interface and write a short technical design that a developer can follow.

Mock-ups: one SVG for each main window or state, numbered 01-name.svg, 1000–1400 pixels wide, with the real words and buttons. Include the empty state and the error state. No external files and no scripts in the SVG. Open each one and check that no text overlaps or is cut off.

design.md, at most three pages:
1. structure: the parts and what each one does; keep the core logic separate from the window, so that it can be tested alone;
2. main data and interfaces;
3. what happens when something goes wrong;
4. third-party components with their licences, or "none";
5. task list in order, one line each, with the feature number (F1…).

Prefer what the platform already offers. Use only tools that are installed on this computer, or list the missing ones as a question for me. Do not add features that are not in the plan.

Read first:
- 00_Requirements/{run}/plan.md
- 00_Requirements/{run}/plan.json

Write exactly these files:
- 00_Requirements/{run}/design.md
- 05_Images/{run}/mockups/*.svg
```

## Before you go on

**This is decision H1.** Look at the mock-ups before the text. Are the features, the criteria and the things you will not do right? Answer every open decision in writing and save it as `00_Requirements/{run}/decisions.md`. No code is written before you approve.

Next: [Acceptance test cases](03_cases.md)
