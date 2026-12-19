# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What is signed

Only release builds of this repository:

- `SoundMixer-Setup.exe` (installer)
- `SoundMixer.exe` (app)
- `SoundMixerAPO.dll` and `SoundMixerAPO-Setup.exe` (audio effect and its installer)

All of them are built by [GitHub Actions](.github/workflows/build.yml) from the source code in this repository. Nothing built on a personal computer is signed. Third-party libraries (NAudio, NAudio.Vorbis, WPF-UI) are open source and are not signed by this project.

## Team

| Role | Member |
|---|---|
| Committers and reviewers | [valkdzx](https://github.com/valkdzx) |
| Approvers | [valkdzx](https://github.com/valkdzx) |

Changes from people outside the team come only through pull requests and are reviewed by a team member before merging. Every signing request is approved manually by an approver.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it, except for the update check described in the [privacy policy](PRIVACY.md), which can be turned off.
