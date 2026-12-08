using Xunit;

namespace HdtPluginLoader.Tests
{
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class SharedRuntimeStateCollection
    {
        public const string Name = "SharedRuntimeState";
    }
}
