# Contribute to Glyph Text Engine

1. Fork the public repository on GitHub. Clone your fork, then create a branch for the change.

   ```text
   git switch -c add-font-profile
   ```

2. Follow the [installation guide](INSTALL.md) to build and install your checkout. For a helper build without installing, run `tools/Build-WindowsHelper.ps1 -OutputDirectory dist` in Windows PowerShell.
3. For font data, follow [Adding a font or encoding](ADDING-FONTS.md). For engine or VBA changes, add a focused regression case where existing tests would miss the behavior.
4. Run [the checks for your change](TESTING.md). Add the new mapping or profile's font hashes and synthetic samples to your PR. Keep private documents and font binaries out of commits.
5. Commit and push your branch to your fork. Open a PR targeting `crxssrazr93/glyph-text-engine:main`. Include expected and actual behavior, the Windows and CorelDRAW versions, test results, and any known coverage gaps.

GitHub runs the mapping data check on pull requests. The CorelDRAW paste and PDF suites run locally on an interactive Windows desktop. Record their results in the PR when you change behavior in either workflow.
