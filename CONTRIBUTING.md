# Contributing to keypaste

A confusing sentence, a bug you can reproduce or a better way to do something is a good place to start.

**Suspect a security problem?** [Report it privately](SECURITY.md#report-a-problem) at <security@keypaste.com>.

## Tell us what you tried

[Open an issue](https://github.com/notinferred/keypaste/issues) with what you wanted to do, what you expected and what happened. For a bug, include your system, keypaste version and the fewest steps that show it. Use a test vault with made-up details. Check screenshots and logs for names, paths and keys before sharing them.

For a feature or a change in behavior, start with an issue so we can agree on the approach before you spend time building it. Small fixes can go straight to a pull request.

## Send a change

For a documentation fix, you can edit the page on GitHub. For code, fork the repository, make a branch and follow the [setup and test instructions](docs/development.md#setup).

1. Keep the change focused. Explain what gets better for someone using keypaste.
2. For a bug, add a test that fails before the fix. Always test changes that affect how keypaste handles secrets, including what people see on screen.
3. Update the affected docs. If people updating need to know, add a [changelog note](CHANGELOG.md).
4. Sign off each commit with `git commit -s`. Under the [Developer Certificate of Origin](https://developercertificate.org/), you confirm you have the right to contribute the change under [keypaste's license](LICENSE).

Open a pull request into `main`. Say how you checked it and what you couldn't try. A screenshot helps for a visual change. If you used AI, read and test its work yourself.

Please follow our [code of conduct](CODE_OF_CONDUCT.md).
