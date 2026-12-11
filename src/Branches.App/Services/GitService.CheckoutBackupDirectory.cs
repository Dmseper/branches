using System.Runtime.InteropServices;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private sealed record ExternalCheckoutDirectory(string Parent, long Device, long Inode)
    {
        internal static ExternalCheckoutDirectory? Create(string root, string prefix, long device)
        {
            // Cross-volume publication relies on Linux writer detection when retiring a displaced file.
            if (!OperatingSystem.IsLinux()) return null;
            var user = GetEffectiveUserId();
            var parents = AncestorsOfWorktree(root);
            // A hook in a containing superproject can also run git add -A.
            var outermostRepository = parents.FindLastIndex(parent => Path.Exists(Path.Combine(parent, ".git")));
            foreach (var parent in parents.Skip(outermostRepository + 1))
            {
                var identity = WorkingTreeFile.CapturePathIdentity(parent);
                if (identity?.Device != device || !TrustedAncestry(parent, user)) continue;
                var path = DirectoryPath(parent, prefix);
                // mkdir is exclusive. Never adopt or clean up a pre-existing name in a shared parent.
                if (MakePrivateDirectory(path, 0x1C0) != 0) continue;
                var created = WorkingTreeFile.CapturePathIdentity(path)!.Value;
                return new(parent, created.Device, created.Inode);
            }
            return null;
        }

        internal string Resolve(string root, string prefix)
        {
            if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Parent) ||
                !AncestorsOfWorktree(root).Contains(Parent, StringComparer.Ordinal))
                throw CheckoutWorktreeChanged();
            var user = GetEffectiveUserId();
            var path = DirectoryPath(Parent, prefix);
            if (!TrustedAncestry(Parent, user) || WorkingTreeFile.CapturePathIdentity(path) is not { } directory ||
                (directory.Mode & 0xF000) != 0x4000 || (directory.Mode & 0x3F) != 0 || directory.Owner != user ||
                directory.Device != Device || directory.Inode != Inode)
                throw CheckoutWorktreeChanged();
            return path;
        }

        private static List<string> AncestorsOfWorktree(string root)
        {
            var result = new List<string>();
            for (var parent = Directory.GetParent(PathUtil.Canonical(root)); parent is not null; parent = parent.Parent)
                result.Add(parent.FullName);
            return result;
        }

        private static string DirectoryPath(string parent, string prefix) =>
            Path.Combine(parent, "." + Path.GetFileName(prefix) + ".files");

        private static bool TrustedAncestry(string parent, uint user)
        {
            for (var current = new DirectoryInfo(parent); current is not null; current = current.Parent)
            {
                if (WorkingTreeFile.CapturePathIdentity(current.FullName) is not { } identity ||
                    (identity.Mode & 0xF000) != 0x4000 || identity.Owner != 0 && identity.Owner != user ||
                    (identity.Mode & (int)(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0 &&
                    (identity.Mode & (int)UnixFileMode.StickyBit) == 0) return false;
            }
            return true;
        }

        [DllImport("libc", EntryPoint = "geteuid")]
        private static extern uint GetEffectiveUserId();

        [DllImport("libc", EntryPoint = "mkdir")]
        private static extern int MakePrivateDirectory(string path, uint mode);
    }
}
