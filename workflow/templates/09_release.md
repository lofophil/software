# 09 · Final check and release

Role: **you**. Nobody else can accept the software.

## 1 Put the evidence together

Write `10_Quality_Control/{run}/summary.md` with one row for each acceptance criterion:

| Criterion | Result | Evidence |
|---|---|---|
| AC1 | pass / fail / not verified | case number, review entry or your own test |

A criterion passes only if there is evidence and no failed case. No evidence means **not verified**.

## 2 Do the manual cases

Go through every case with the result `manual`, on the computer where the software will be used, and write down what you saw. Then use the software for your real purpose, not only for the cases.

## 3 Look for what must not become public

Search the source, the documents and the screenshots for keys, passwords, e-mail addresses, personal folder paths, names and access codes. A search can report harmless text and can also miss something, so open the files as well. Check the licence of every third-party component.

## 4 Decision H2

- **Accept**: the core problem is solved, no "must" case fails, and you can live with everything that is not verified.
- **Return**: write what you did, what happened and what you expected, and name the step to repeat.

## 5 Release

1. Use a version number that has never been published.
2. Calculate the SHA-256 of every download and put the list in `SHA256SUMS.txt`. PowerShell: `Get-FileHash file.zip`. macOS: `shasum -a 256 file.zip`. Linux: `sha256sum file.zip`.
3. Publish the source, the downloads, the checksums, the README and the changelog. Say in the README what was not verified.
4. Download your own release once and start it.

## 6 When a user finds a problem

Reproduce it, add a case for it, then start again at [Development](04_develop.md) on a copy. Build, test and review again, raise the version number, and keep the old downloads. Say in the changelog what was wrong.

Back to the [overview](README.md)
