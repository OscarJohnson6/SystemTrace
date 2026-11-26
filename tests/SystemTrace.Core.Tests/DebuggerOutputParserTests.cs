using SystemTrace.Core.Analysis;

namespace SystemTrace.Core.Tests;

public class DebuggerOutputParserTests
{
    // Shaped like cdb's "!analyze -v" for a kernel minidump (abridged; addresses made up).
    private const string KernelAnalysis = """
        Loading Dump File [C:\dumps\112426-11703-01.dmp]
        Mini Kernel Dump File: Only registers and stack trace are available

        *******************************************************************************
        *                        Bugcheck Analysis                                    *
        *******************************************************************************

        SYSTEM_THREAD_EXCEPTION_NOT_HANDLED (7e)
        This is a very common BugCheck.  Usually the exception address pinpoints
        the driver/function that caused the problem.
        Arguments:
        Arg1: ffffffffc0000005, The exception code that was not handled

        KEY_VALUES_STRING: 1

            Key  : Failure.Bucket
            Value: AV_nvlddmkm!unknown_function

        BUGCHECK_CODE:  7e

        BUGCHECK_P1: ffffffffc0000005

        PROCESS_NAME:  System

        STACK_TEXT:
        ffffa08f`2b4c6f08 fffff806`3d6a9b29     : 00000000`0000007e ffffffff`c0000005 : nt!KeBugCheckEx
        ffffa08f`2b4c6f10 fffff806`3d6a1234     : 00000000`00000000 00000000`00000000 : nvlddmkm+0x1a2b3c
        ffffa08f`2b4c6f18 fffff806`3d6a5678     : 00000000`00000000 00000000`00000000 : nt!PspSystemThreadStartup+0x5a

        SYMBOL_NAME:  nvlddmkm+1a2b3c

        MODULE_NAME: nvlddmkm

        IMAGE_NAME:  nvlddmkm.sys

        IMAGE_VERSION:  32.0.15.6094

        FAILURE_BUCKET_ID:  AV_nvlddmkm!unknown_function

        Followup:     MachineOwner
        ---------
        """;

    [Fact]
    public void ExtractsTheBlamedModuleFunctionBucketAndStack()
    {
        var findings = DebuggerOutputParser.Parse(KernelAnalysis);

        Assert.NotNull(findings);
        Assert.Equal("nvlddmkm", findings.ModuleName);
        Assert.Equal("nvlddmkm.sys", findings.ImageName);
        Assert.Equal("32.0.15.6094", findings.ImageVersion);
        Assert.Equal("nvlddmkm+1a2b3c", findings.SymbolName);
        Assert.Equal("System", findings.ProcessName);
        Assert.Equal("AV_nvlddmkm!unknown_function", findings.FailureBucket);
        Assert.Equal(["nt!KeBugCheckEx", "nvlddmkm+0x1a2b3c", "nt!PspSystemThreadStartup+0x5a"], findings.Stack);
        Assert.False(findings.BlamesKernel);
        Assert.False(findings.SymbolsMissing);
    }

    [Fact]
    public void KernelBlameAndMissingSymbolsAreFlagged()
    {
        var output = KernelAnalysis
            .Replace("MODULE_NAME: nvlddmkm", "MODULE_NAME: nt", StringComparison.Ordinal)
            .Replace("IMAGE_NAME:  nvlddmkm.sys", "IMAGE_NAME:  ntkrnlmp.exe", StringComparison.Ordinal)
            + "\n*** ERROR: Symbol file could not be found.  Defaulted to export symbols for ntkrnlmp.exe\n";

        var findings = DebuggerOutputParser.Parse(output);

        Assert.True(findings!.BlamesKernel);
        Assert.True(findings.SymbolsMissing);
    }

    [Fact]
    public void OutputWithoutAnAnalysisGivesNothing()
    {
        Assert.Null(DebuggerOutputParser.Parse("Microsoft (R) Windows Debugger Version 10.0\ncould not open dump file\n"));
    }
}
