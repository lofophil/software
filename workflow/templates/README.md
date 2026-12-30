# Task templates

These are the steps of the AI App software workflow as English prompts, adapted for work by hand. They work with any AI assistant that can read and write files. With a chat-only assistant, you attach the files, save the answers and run the commands yourself.

## How to use them

1. Create a project folder with these subfolders: `00_Requirements`, `04_Code`, `05_Images`, `08_Results`, `09_Documents`, `10_Quality_Control`, `12_Logs`.
2. Choose a short name for the software, such as `log-checker`, and use it wherever a template says `{run}`.
3. Start a new chat for each step. Give it the [common rules](00_rules.md), your request and the template.
4. Do the check under "Before you go on". Continue only when the files exist and the check is satisfied.

## Order

| No. | Step | Who | Needs | Result |
|---|---|---|---|---|
| 01 | [Plan](01_plan.md) | AI: Product Owner | your request | plan with numbered criteria |
| 02 | [Interface and technical design](02_design.md) | AI: Designer | 01 | mock-ups, design |
| | **H1: approve the plan** | you | 01, 02 | written decisions |
| 03 | [Acceptance test cases](03_cases.md) | AI: Test Engineer | H1 | test cases |
| 04 | [Development](04_develop.md) | AI: Developer | H1 | source, unit tests, `build.json` |
| 05 | [Build, package and start](05_build.md) | you and your computer | 04 | release, real output |
| 06 | [Hands-on test](06_test.md) | AI: Test Engineer, with you | 03, 05 | results in four states |
| 07 | [Code review](07_review.md) | AI: Independent Reviewer | 04, 05 | review, criteria |
| 08 | [Manual and release notes](08_docs.md) | AI: Release Editor | 06, 07 | manual, README, changelog |
| 09 | [Final check and release](09_release.md) | you | all | **H2: accept or return** |

Steps whose needs are finished can run at the same time: 03 with 04, and 06 with 07. The chat for 03 must not see the code.

```mermaid
flowchart LR
  P[01 Plan] --> D[02 Design] --> H1{{H1 You approve}}
  H1 --> C[03 Test cases] --> T[06 Hands-on test]
  H1 --> V[04 Development] --> B[05 Build and start]
  B --> T & R[07 Code review]
  B -. fails .-> V
  T & R -. revise, at most 2 rounds .-> V
  T & R --> M[08 Manual] --> H2{{H2 You accept}}
```

## Four results, not two

| Result | Meaning |
|---|---|
| pass | it was run, and the evidence shows the expected result |
| fail | it was run, and the result was different |
| unverified | nobody could run it, or the evidence is missing; this is not a pass |
| manual | a person has to do it on the real computer |

## Licence

CC BY 4.0: use and adapt the templates freely, also commercially, with credit to "AI App by lofophil, https://github.com/lofophil/software".
