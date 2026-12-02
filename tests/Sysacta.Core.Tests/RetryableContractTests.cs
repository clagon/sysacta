using Sysacta.Core.Auditing;
using Sysacta.Core.Security;
using Sysacta.Core.Tools;

namespace Sysacta.Core.Tests;

/// <summary>
/// S3-009: spec §9 "retryable only when no side effect happened". The executor decides it wherever it can tell (before
/// the start point, after it); a tool's own error after its start point is trusted only as an explicit, reviewed claim
/// that its OS write never ran (e.g. a refusal re-checked under the lock, power_release_gate's StillRunning).
/// </summary>
public class RetryableContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class AfterStartTool(Func<ToolOutcome<EchoData>> after, bool start = true) : SysactaTool<EchoArgs, EchoData>
    {
        public override ToolDescriptor Descriptor { get; } = new("power_set_contract", ToolCategories.Power, "x", "x", DefaultPolicy.Off, ReadOnly: false, AuditedArguments: [], TimeSpan.FromMilliseconds(300));

        protected override Task<ToolOutcome<EchoData>> ExecuteAsync(EchoArgs args, ToolExecution execution, CancellationToken cancellationToken)
        {
            if (start)
            {
                execution.BeginSideEffect();
            }

            return Task.FromResult(after());
        }
    }

    private static async Task<ToolResult> Run(Func<ToolOutcome<EchoData>> after, bool start = true)
    {
        var tool = new AfterStartTool(after, start);
        var h = new Harness(null, tool);
        var (caller, _) = h.Store.AddClient("c1", tool.Name);
        return await h.Executor.ExecuteAsync(caller, tool.Name, TestJson.Args(new { value = 1 }), Ct);
    }

    public static TheoryData<string> AfterStartOutcomes => ["partial", "unknown", "unknown-exception", "unexpected-exception", "timeout"];

    [Theory]
    [MemberData(nameof(AfterStartOutcomes))]
    public async Task After_the_start_point_an_uncertain_or_partial_outcome_is_never_retryable_even_if_the_tool_says_so(string kind)
    {
        var r = await Run(() => kind switch
        {
            "partial" => ToolOutcome.Partial(new EchoData(1), Verification.Unknown, ErrorCodes.VerificationFailed, "x") with { Error = new ToolError(ErrorCodes.VerificationFailed, "x", true) },
            "unknown" => ToolOutcome.Unknown(new EchoData(1), ErrorCodes.OsApiError, "x") with { Error = new ToolError(ErrorCodes.OsApiError, "x", true) },
            "unknown-exception" => throw new ToolOutcomeUnknownException(ErrorCodes.OsApiError, "x"),
            "unexpected-exception" => throw new InvalidOperationException("internal detail"),
            _ => Block(),
        });

        Assert.NotEqual(ToolStatus.Success, r.Status);
        Assert.NotEqual(ToolStatus.Error, r.Status); // the change may have happened: never reported as a plain error
        Assert.False(r.Error!.Retryable);
    }

    [Theory]
    [InlineData("unexpected-exception")]
    [InlineData("timeout")]
    public async Task Before_the_start_point_the_executor_reports_nothing_changed(string kind)
    {
        var r = await Run(() => kind == "timeout" ? Block() : throw new InvalidOperationException("internal detail"), start: false);

        Assert.Equal(ToolStatus.Error, r.Status);
        Assert.Equal(kind == "timeout", r.Error!.Retryable); // a timeout before the start is retryable; an internal error is not claimed retryable
        Assert.DoesNotContain("internal detail", r.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tools_explicit_nothing_changed_refusal_after_the_start_point_keeps_its_retryable_flag()
    {
        // The documented exception (docs/tools.md): only for a refusal the tool proves happened before any OS write.
        var r = await Run(() => throw new ToolFailureException(ErrorCodes.TargetChanged, "Nothing was changed; retry.", retryable: true));

        Assert.Equal(ToolStatus.Error, r.Status);
        Assert.True(r.Error!.Retryable);
    }

    private static ToolOutcome<EchoData> Block()
    {
        Thread.Sleep(TimeSpan.FromSeconds(2)); // a native call that outlives the 300 ms timeout
        return new ToolOutcome<EchoData>(new EchoData(1), Verification.Verified);
    }
}
