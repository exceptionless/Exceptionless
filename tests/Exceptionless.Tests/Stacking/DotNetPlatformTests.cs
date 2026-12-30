using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.DotNet;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class DotNetPlatformTests : TestWithLoggingBase
{
    private readonly DotNetPlatform _platform = new();

    public DotNetPlatformTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("FishNet.Component.Transforming.NetworkTransform.GetChanged (FishNet.Component.Transforming.NetworkTransform+TransformData transformData) (at Assets/FishNet/Runtime/NetworkTransform.cs:1831)", "FishNet.Component.Transforming.NetworkTransform.GetChanged", "Assets/FishNet/Runtime/NetworkTransform.cs", 1831)]
    [InlineData("Acme.Game.PlayerController:Update () (at Assets/Scripts/PlayerController.cs:42)", "Acme.Game.PlayerController.Update", "Assets/Scripts/PlayerController.cs", 42)]
    [InlineData("Acme.Game.PlayerController:Jump(Single) (at Assets/Scripts/PlayerController.cs:57)", "Acme.Game.PlayerController.Jump", "Assets/Scripts/PlayerController.cs", 57)]
    [InlineData("System.ArraySegment`1[T]..ctor (T[] array, System.Int32 offset, System.Int32 count) (at <00000000000000000000000000000000>:0)", "System.ArraySegment..ctor", null, null)]
    public void Parse_UnityLogFormat_ReadsTheMethodAndLocation(string line, string expectedKey, string? expectedFile, int? expectedLine)
    {
        // Arrange is provided by the theory data.

        // Act
        var frame = Assert.Single(_platform.Parse(line, StackingVersions.Latest).Frames);

        // Assert
        Assert.Equal(expectedKey, GetKey(frame));
        Assert.Equal(expectedFile, frame.FileName);
        Assert.Equal(expectedLine, frame.LineNumber);
        Assert.Equal(1, _platform.CountFrameLines(line, StackingVersions.Latest));
    }

    [Theory]
    [InlineData("   at IEnumerable<string> Program.Iterator(int startAt)+MoveNext()", "   at Program.<Iterator>d__3.MoveNext()")]
    [InlineData("   at async Task<string> Program.MethodAsync<TValue>(TValue value)", "   at Program.<MethodAsync>d__5`1.MoveNext()")]
    [InlineData("   at string Program+GenericClass<TSuperType>.GenericMethod<TSubType>(ref TSubType value)", "   at Program.GenericClass`1.GenericMethod[TSubType](TSubType& value)")]
    [InlineData("   at bool System.Linq.Enumerable+SelectEnumerableIterator<TSource, TResult>.MoveNext()", "   at System.Linq.Enumerable.SelectEnumerableIterator`2.MoveNext()")]
    [InlineData("   at string string.Join(string separator, IEnumerable<string> values)", "   at System.String.Join(String separator, IEnumerable`1 values)")]
    [InlineData("   at string Program.Method(string value)+()=>{} [1]", "   at Program.<>c__DisplayClass8_0.<Method>b__1()")]
    [InlineData("   at int Program.RefMethod(in string value)+LocalFuncParam(string val)", "   at Program.<RefMethod>g__LocalFuncParam|10_0(String val, <>c__DisplayClass10_0& )")]
    [InlineData("   at (string val, bool) Program.Method(string value)", "   at Program.Method(String value)")]
    [InlineData("   at void static Program()+(string s, bool b)=>{}", "   at Program.<>c.<.cctor>b__18_0(String s, Boolean b)")]
    [InlineData("   at new Program(Action action)", "   at Program..ctor(Action action)")]
    [InlineData("   at async Task Acme.Orders.OrderService.SaveAsync(int id) in C:\\src\\OrderService.cs:line 42", "   at Acme.Orders.OrderService.<SaveAsync>d__4.MoveNext() in C:\\src\\OrderService.cs:line 42")]
    public void Parse_DemystifiedFrame_StacksWithThePlainFrame(string demystified, string plain)
    {
        // Arrange is provided by the theory data.

        // Act
        var demystifiedFrame = Assert.Single(_platform.Parse(demystified, StackingVersions.Latest).Frames);
        var plainFrame = Assert.Single(_platform.Parse(plain, StackingVersions.Latest).Frames);

        // Assert
        Assert.Equal(GetKey(plainFrame), GetKey(demystifiedFrame));
        Assert.Equal(plainFrame.FileName, demystifiedFrame.FileName);
        Assert.Equal(plainFrame.LineNumber, demystifiedFrame.LineNumber);
    }

    [Theory]
    [InlineData("    at async Promise.all (index 0)")]
    [InlineData("    at async Object.handler (/app/src/handler.js:12:5)")]
    [InlineData("    at new Foo (/app/src/foo.js:3:9)")]
    public void CountFrameLines_JavaScriptAsyncFrames_AreNotDotNetFrames(string line)
    {
        // Arrange is provided by the theory data.

        // Act
        int count = _platform.CountFrameLines(line, StackingVersions.Latest);

        // Assert
        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("   at Acme.Import.CsvReader.ReadRows(TextReader reader)+MoveNext() in /src/Acme.Import/CsvReader.cs:line 12", "/src/Acme.Import/CsvReader.cs", 12)]
    [InlineData("   at Acme.Import.CsvReader.ReadRows(TextReader reader)+MoveNext()", null, null)]
    public void Parse_Net9StateMachineSuffix_ReadsTheMethodAndLocation(string line, string? expectedFile, int? expectedLine)
    {
        // Arrange is provided by the theory data.

        // Act
        var frame = Assert.Single(_platform.Parse(line, StackingVersions.Latest).Frames);

        // Assert
        Assert.Equal("Acme.Import.CsvReader.ReadRows", GetKey(frame));
        Assert.Equal(expectedFile, frame.FileName);
        Assert.Equal(expectedLine, frame.LineNumber);
    }

    [Fact]
    public void GetKey_TopLevelLambdas_AreToldApartByTheirParameters()
    {
        // Arrange
        const string trace = """
               at Program.<>c.<<Main>$>b__0_2(Int32 id, AppDbContext db) in /src/Acme.Api/Program.cs:line 31
               at Program.<>c.<<Main>$>b__0_1(CreateOrder order, AppDbContext db) in /src/Acme.Api/Program.cs:line 24
               at Program.<>c__DisplayClass0_0.<<Main>$>b__3(<>c__DisplayClass0_0& ) in /src/Acme.Api/Program.cs:line 40
               at Acme.Billing.InvoiceCalculator.<>c.<GetTotals>b__3_1(Invoice invoice) in /src/InvoiceCalculator.cs:line 12
            """;

        // Act
        var keys = _platform.Parse(trace, StackingVersions.Latest).Frames.Select(GetKey).ToList();

        // Assert
        Assert.Equal(["Program.Main.lambda(Int32, AppDbContext)", "Program.Main.lambda(CreateOrder, AppDbContext)", "Program.Main.lambda", "Acme.Billing.InvoiceCalculator.GetTotals.lambda"], keys);
    }

    [Theory]
    [InlineData("   at Program.<>c.<<Main>$>b__0_2(Int32 id, AppDbContext db) in /src/Acme.Api/Program.cs:line 31", true)]
    [InlineData("   at Program.<>c.<<<Main>$>b__0_2>d.MoveNext() in /src/Acme.Api/Program.cs:line 31", false)]
    [InlineData("   at Program.<>c.<<Main>$>b__0_0() in /src/Acme.Api/Program.cs:line 12", false)]
    [InlineData("   at Acme.Orders.OrderService.<>c.<<SaveAsync>b__3_0>d.MoveNext() in /src/OrderService.cs:line 20", true)]
    public void GetKey_TopLevelLambdaWithoutParameters_IsNotReliable(string line, bool expected)
    {
        // Arrange
        var frame = Assert.Single(_platform.Parse(line, StackingVersions.Latest).Frames);

        // Act
        var key = _platform.GetKey(frame, _platform.Describe(frame, StackingVersions.Latest), StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, key.IsReliable);
    }

    [Theory]
    [InlineData("  at UIKit.UIApplication.Main (System.String[] args, System.Type principalClass, System.Type delegateClass) [0x00000] in UIApplication.cs:68\n  at Acme.Mobile.iOS.Application.Main (System.String[] args) [0x00001] in Application.cs:26")]
    [InlineData("   at System.Windows.Forms.Application.Run(Form mainForm)\n   at Acme.Desktop.Program.Main() in C:\\src\\Program.cs:line 19")]
    public void Parse_RunLoopCaller_IsSkipped(string trace)
    {
        // Arrange is provided by the theory data.

        // Act
        var frames = _platform.Parse(trace, StackingVersions.Latest).Frames;

        // Assert
        Assert.Equal(2, frames.Count);
        Assert.False(_platform.IsSkippedFrame(frames[0], StackingVersions.Latest));
        Assert.True(_platform.IsSkippedFrame(frames[1], StackingVersions.Latest));
    }

    [Fact]
    public void PrepareFrames_ClientSentRunLoopCaller_IsSkipped()
    {
        // Arrange
        List<StackFrame> frames =
        [
            new() { DeclaringNamespace = "Acme.Desktop", DeclaringType = "MainForm", Name = "OnSave" },
            new() { DeclaringNamespace = "System.Windows.Forms", DeclaringType = "Application", Name = "Run" },
            new() { DeclaringNamespace = "Acme.Desktop", DeclaringType = "Program", Name = "Main" }
        ];

        // Act
        bool marked = _platform.PrepareFrames(frames, StackingVersions.Latest);

        // Assert
        Assert.True(marked);
        Assert.False(_platform.IsSkippedFrame(frames[0], StackingVersions.Latest));
        Assert.True(_platform.IsSkippedFrame(frames[2], StackingVersions.Latest));
        Assert.False(_platform.PrepareFrames(frames, StackingVersions.Latest));
    }

    [Theory]
    [InlineData("   at System.Runtime.EH.RhThrowHwEx(UInt32, ExInfo*)", true)]
    [InlineData("   at System.Runtime.ExceptionServices.InternalCalls.<RhpSfiInit>g____PInvoke|0_0(System.Runtime.StackFrameIterator*, Void*, Byte, Boolean*)", true)]
    [InlineData("   at System.Runtime.CompilerServices.TaskAwaiter.HandleNonSuccessAndDebuggerNotification(Task task)", false)]
    public void IsRuntimeFrame_NativeAotExceptionDispatch_IsTheRuntimes(string line, bool expected)
    {
        // Arrange
        var frame = Assert.Single(_platform.Parse(line, StackingVersions.Latest).Frames);

        // Act
        bool isRuntime = _platform.IsRuntimeFrame(frame, _platform.Describe(frame, StackingVersions.Latest), StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, isRuntime);
    }

    private string GetKey(StackFrame frame)
    {
        var description = _platform.Describe(frame, StackingVersions.Latest);
        return _platform.GetKey(frame, description, StackingVersions.Latest).Key;
    }
}
