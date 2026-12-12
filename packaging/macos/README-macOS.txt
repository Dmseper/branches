Branches for macOS

1. Choose the archive for your Mac. Use arm64 for Apple silicon or x64
   for Intel. Extract it and move Branches.app to Applications.

2. In Terminal, run git --version. If Git is missing, install the Apple
   command line tools with xcode-select --install or use brew install git.

3. Open Branches from Applications. Release builds have an ad hoc signature
   and no Apple Developer ID. If macOS blocks the first launch, verify the
   archive against SHA256SUMS.txt from the same release. If you trust the
   download, use Open Anyway in System Settings > Privacy & Security.

4. Add an existing Git repository or a folder containing several repositories.
   For private remotes, configure Git credentials before fetching or pushing.
