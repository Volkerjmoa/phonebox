using Xunit;

// The plugin tests write to the temp directory, and parallel classes
// occasionally hit a transient IOException (install.writeFailed) on the
// slower arm64 runner. Run test classes one at a time to avoid that.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
