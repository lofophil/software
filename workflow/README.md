# From idea to app: the AI App workflow

This is the workflow behind the software in this repository, written so that you can follow it with your own AI assistant. It answers one question: when the AI says "done", how do you know that the software works?

You decide twice. At **H1** you approve the plan before any code is written. At **H2** you try the software yourself and accept or return it. (The course calls them Gate 1 and Gate 2.)

**Start here: [task templates](templates/README.md).**

## Five ideas

1. **Criteria before code.** Every wish becomes a numbered statement that can pass or fail, and the number follows it to the release.
2. **Tests before looking.** The test cases are written from the plan by a chat that has not seen the code.
3. **Commands, not claims.** Building, testing and packaging are run outside the chat. Their real output decides.
4. **Another pair of eyes.** The chat that wrote the code never reviews it.
5. **"Not verified" is a result.** What nobody has run is written down as such, also in the public README.

## What you need

- An AI assistant, best one that can read and write files in a folder.
- The build tools of the language you choose, installed by you from their official source.
- A computer without confidential files, because the assistant works with your rights.

The steps do not depend on the language or the operating system. The two programs in this repository are Windows desktop software written in C# with .NET.

## Real examples in this repository

| Idea | Look at |
|---|---|
| Say what was tested and what was not | [subtitle-display/README.md](../subtitle-display/README.md) |
| A fault found after release, corrected in a new version | [subtitle-display/CHANGELOG.md](../subtitle-display/CHANGELOG.md) |
| Core logic separate from the window | [OmniDeck.Core](../omnideck/src/OmniDeck.Core) and [OmniDeck.App](../omnideck/src/OmniDeck.App) |
| Automatic tests | [omnideck/tests](../omnideck/tests) |
| Installer script and fixed tool version | [OmniDeck.iss](../omnideck/installer/OmniDeck.iss), [global.json](../omnideck/global.json) |
| Downloads with checksums | [Releases](https://github.com/lofophil/software/releases) |

## Limits

- The software here was made with a private program that runs these steps, builds, tests and returns work automatically. That program is not included. By hand, you do the build, the final check and the returns yourself.
- The templates are adapted from that program. As of 30 December 2026 nobody has made a complete software with these English templates by hand.
- No comparison was made. We do not claim that this way is faster or gives better software.
- Tests and reviews find many faults, not all. You are responsible for what you publish.

## Licence

The guide and the templates in this folder: [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), with credit to "AI App by lofophil, https://github.com/lofophil/software" and a note if you changed something. The source code of the programs has its own licence in each folder.
