#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

internal static class FileConversationStateStoreTestsConstants
{
    public const string TestFlowId = "test_flow";
    public const string TestStepId = "step_1";
    public const string TestVariableName = "test_var";
    public const string TestVariableValue = "test_value";
    public const string JsonFileExtension = ".json";
    public const string JsonTempFileExtension = ".json.tmp";
    public static readonly TimeSpan AssertionTimeout = TimeSpan.FromSeconds(1);
}