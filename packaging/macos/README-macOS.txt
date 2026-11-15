Branches for macOS
==================

The app is not signed with an Apple Developer ID. Before the first launch, remove its quarantine
attribute and sign it locally using Terminal. Signing requires the Xcode command line tools;
install them with xcode-select --install if needed.

    cd ~/Downloads                      # the folder where the archive was extracted
    xattr -dr com.apple.quarantine Branches.app
    codesign --force --deep -s - Branches.app

Then move Branches.app to Applications and launch it as usual.
On Intel Macs, signing is optional; the xattr command (or "Open" from the Finder context menu) is enough.

git is required: xcode-select --install or brew install git.
