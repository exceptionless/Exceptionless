using System.Text.Json;
using System.Text.Json.Nodes;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Serializer.Models;

/// <summary>
/// Tests for DataDictionary.GetValue extension method.
/// Verifies deserialization from typed objects, Dictionary (Elasticsearch), JSON strings, and round-trips.
/// </summary>
public class DataDictionaryTests : TestWithServices
{
    private readonly ITextSerializer _serializer;

    public DataDictionaryTests(ITestOutputHelper output) : base(output)
    {
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public void GetValue_DirectUserInfoType_ReturnsTypedValue()
    {
        // Arrange
        var userInfo = new UserInfo("test@example.com", "Test User");
        var data = new DataDictionary { { "user", userInfo } };

        // Act
        var result = data.GetValue<UserInfo>("user", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("test@example.com", result.Identity);
        Assert.Equal("Test User", result.Name);
    }

    [Fact]
    public void GetValue_DirectStringType_ReturnsStringValue()
    {
        // Arrange
        var data = new DataDictionary { { "version", "1.0.0" } };

        // Act
        string? result = data.GetValue<string>("version", _serializer);

        // Assert
        Assert.Equal("1.0.0", result);
    }

    [Fact]
    public void GetValue_DirectIntType_ReturnsIntValue()
    {
        // Arrange
        var data = new DataDictionary { { "count", 42 } };

        // Act
        int result = data.GetValue<int>("count", _serializer);

        // Assert
        Assert.Equal(42, result);
    }

    [Fact]
    public void GetValue_DictionaryWithUserInfo_ReturnsTypedUserInfo()
    {
        // Arrange - Dictionary<string, object?> comes from Elasticsearch via new Elastic client + ObjectToInferredTypesConverter
        var dict = new Dictionary<string, object?> { ["identity"] = "dict@test.com", ["name"] = "Dict User" };
        var data = new DataDictionary { { "user", dict } };

        // Act
        var result = data.GetValue<UserInfo>("user", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("dict@test.com", result.Identity);
        Assert.Equal("Dict User", result.Name);
    }

    [Fact]
    public void GetValue_DictionaryWithError_ReturnsTypedError()
    {
        // Arrange - simulates ObjectToInferredTypesConverter output (snake_case keys from ES)
        var dict = new Dictionary<string, object?>
        {
            ["message"] = "Test error",
            ["type"] = "System.Exception",
            ["stack_trace"] = new List<object?>
            {
                new Dictionary<string, object?> { ["name"] = "TestMethod", ["declaring_namespace"] = "Tests", ["declaring_type"] = "TestClass" }
            }
        };
        var data = new DataDictionary { { "@error", dict } };

        // Act
        var result = data.GetValue<Error>("@error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Test error", result.Message);
        Assert.Equal("System.Exception", result.Type);
        Assert.NotNull(result.StackTrace);
        Assert.Single(result.StackTrace);
    }

    [Fact]
    public void GetValue_DictionaryWithRequestInfo_ReturnsTypedRequestInfo()
    {
        // Arrange
        var dict = new Dictionary<string, object?>
        {
            ["http_method"] = "GET",
            ["path"] = "/api/test",
            ["host"] = "localhost",
            ["port"] = 443,
            ["is_secure"] = true,
            ["client_ip_address"] = "127.0.0.1"
        };
        var data = new DataDictionary { { "@request", dict } };

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("GET", result.HttpMethod);
        Assert.Equal("/api/test", result.Path);
        Assert.Equal("localhost", result.Host);
        Assert.Equal(443, result.Port);
        Assert.True(result.IsSecure);
    }

    [Fact]
    public void GetValue_DictionaryWithPascalCaseRequestInfo_ReturnsTypedRequestInfo()
    {
        // Arrange
        var dict = new Dictionary<string, object?>
        {
            ["HttpMethod"] = "POST",
            ["Path"] = "/api/pascal",
            ["Host"] = "localhost",
            ["Port"] = 8443,
            ["IsSecure"] = true,
            ["ClientIpAddress"] = "127.0.0.2"
        };
        var data = new DataDictionary { { "@request", dict } };

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("POST", result.HttpMethod);
        Assert.Equal("/api/pascal", result.Path);
        Assert.Equal("localhost", result.Host);
        Assert.Equal(8443, result.Port);
        Assert.True(result.IsSecure);
        Assert.Equal("127.0.0.2", result.ClientIpAddress);
    }

    [Fact]
    public void GetValue_DictionaryWithEnvironmentInfo_ReturnsTypedEnvironmentInfo()
    {
        // Arrange
        var dict = new Dictionary<string, object?>
        {
            ["machine_name"] = "TEST-MACHINE",
            ["processor_count"] = 8,
            ["total_physical_memory"] = 16000000000L,
            ["o_s_name"] = "Windows",
            ["o_s_version"] = "10.0"
        };
        var data = new DataDictionary { { "@environment", dict } };

        // Act
        var result = data.GetValue<EnvironmentInfo>("@environment", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("TEST-MACHINE", result.MachineName);
        Assert.Equal(8, result.ProcessorCount);
        Assert.Equal("Windows", result.OSName);
        Assert.Equal("10.0", result.OSVersion);
    }

    [Fact]
    public void GetValue_DictionaryWithPascalCaseEnvironmentInfo_ReturnsTypedEnvironmentInfo()
    {
        // Arrange
        var dict = new Dictionary<string, object?>
        {
            ["MachineName"] = "PASCAL-MACHINE",
            ["ProcessorCount"] = 16,
            ["TotalPhysicalMemory"] = 32000000000L,
            ["OSName"] = "Windows",
            ["OSVersion"] = "11.0"
        };
        var data = new DataDictionary { { "@environment", dict } };

        // Act
        var result = data.GetValue<EnvironmentInfo>("@environment", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("PASCAL-MACHINE", result.MachineName);
        Assert.Equal(16, result.ProcessorCount);
        Assert.Equal(32000000000L, result.TotalPhysicalMemory);
        Assert.Equal("Windows", result.OSName);
        Assert.Equal("11.0", result.OSVersion);
    }

    [Fact]
    public void GetValue_DictionaryWithNestedError_ReturnsNestedHierarchy()
    {
        // Arrange - simulates nested object from ObjectToInferredTypesConverter
        var dict = new Dictionary<string, object?>
        {
            ["message"] = "Outer error",
            ["type"] = "OuterException",
            ["inner"] = new Dictionary<string, object?>
            {
                ["message"] = "Inner error",
                ["type"] = "InnerException"
            }
        };
        var data = new DataDictionary { { "@error", dict } };

        // Act
        var result = data.GetValue<Error>("@error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Outer error", result.Message);
        Assert.NotNull(result.Inner);
        Assert.Equal("Inner error", result.Inner.Message);
    }

    [Fact]
    public void GetValue_JsonStringWithUserInfo_ReturnsTypedUserInfo()
    {
        // Arrange - Using snake_case which is the serialized format
        /* language=json */
        const string json = """{"identity":"string@test.com","name":"JSON String User"}""";
        var data = new DataDictionary { { "user", json } };

        // Act
        var result = data.GetValue<UserInfo>("user", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("string@test.com", result.Identity);
        Assert.Equal("JSON String User", result.Name);
    }

    [Fact]
    public void GetValue_JsonStringWithError_ReturnsTypedError()
    {
        // Arrange
        /* language=json */
        const string json = """{"message":"JSON string error","type":"System.ArgumentException","stack_trace":[{"name":"Method1","declaring_namespace":"Ns","declaring_type":"Class1"}]}""";
        var data = new DataDictionary { { "@error", json } };

        // Act
        var result = data.GetValue<Error>("@error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("JSON string error", result.Message);
        Assert.Equal("System.ArgumentException", result.Type);
    }

    [Fact]
    public void GetValue_JsonStringWithRequestInfo_ReturnsTypedRequestInfo()
    {
        // Arrange
        /* language=json */
        const string json = """{"http_method":"POST","path":"/api/events","host":"api.example.com","port":443,"is_secure":true}""";
        var data = new DataDictionary { { "@request", json } };

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("POST", result.HttpMethod);
        Assert.Equal("/api/events", result.Path);
    }

    [Fact]
    public void GetValue_JsonStringWithEnvironmentInfo_ReturnsTypedEnvironmentInfo()
    {
        // Arrange
        /* language=json */
        const string json = """{"machine_name":"STRING-MACHINE","processor_count":16}""";
        var data = new DataDictionary { { "@environment", json } };

        // Act
        var result = data.GetValue<EnvironmentInfo>("@environment", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("STRING-MACHINE", result.MachineName);
        Assert.Equal(16, result.ProcessorCount);
    }

    [Fact]
    public void GetValue_JsonStringWithSimpleError_ReturnsTypedSimpleError()
    {
        // Arrange
        /* language=json */
        const string json = """{"message":"Simple error message","type":"CustomError","stack_trace":"at Test.Method()"}""";
        var data = new DataDictionary { { "@simple_error", json } };

        // Act
        var result = data.GetValue<SimpleError>("@simple_error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Simple error message", result.Message);
        Assert.Equal("CustomError", result.Type);
    }

    [Fact]
    public void GetValue_JsonStringWithNestedError_ReturnsNestedHierarchy()
    {
        // Arrange
        /* language=json */
        const string json = """{"message":"Outer error","type":"OuterException","inner":{"message":"Inner error","type":"InnerException"}}""";
        var data = new DataDictionary { { "@error", json } };

        // Act
        var result = data.GetValue<Error>("@error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Outer error", result.Message);
        Assert.NotNull(result.Inner);
        Assert.Equal("Inner error", result.Inner.Message);
    }

    [Fact]
    public void GetValue_NonJsonString_ReturnsNull()
    {
        // Arrange
        var data = new DataDictionary { { "text", "not json" } };

        // Act
        var result = data.GetValue<UserInfo>("text", _serializer);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void GetValue_MissingKey_ThrowsKeyNotFoundException()
    {
        // Arrange
        var data = new DataDictionary();

        // Act & Assert
        Assert.Throws<KeyNotFoundException>(() => data.GetValue<UserInfo>("nonexistent", _serializer));
    }

    [Fact]
    public void GetValue_NullValue_ReturnsNull()
    {
        // Arrange
        var data = new DataDictionary { { "nullable", null! } };

        // Act
        var result = data.GetValue<UserInfo>("nullable", _serializer);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void GetValue_IncompatibleType_ReturnsNull()
    {
        // Arrange
        var data = new DataDictionary { { "number", 42 } };

        // Act
        var result = data.GetValue<UserInfo>("number", _serializer);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void GetValue_MalformedJsonString_ReturnsDefaultProperties()
    {
        // Arrange
        /* language=json */
        const string json = """{"foo":"bar"}""";
        var data = new DataDictionary { { "user", json } };

        // Act
        var result = data.GetValue<UserInfo>("user", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Null(result.Identity);
    }

    [Fact]
    public void Deserialize_DataDictionaryWithUserInfoAfterRoundTrip_PreservesTypedData()
    {
        // Arrange
        var data = new DataDictionary
        {
            { "@user", new UserInfo("user@test.com", "Test User") }
        };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.True(deserialized.ContainsKey("@user"));
        var userInfo = deserialized.GetValue<UserInfo>("@user", _serializer);
        Assert.NotNull(userInfo);
        Assert.Equal("user@test.com", userInfo.Identity);
        Assert.Equal("Test User", userInfo.Name);
    }

    [Fact]
    public void Deserialize_DataDictionaryWithMixedTypesAfterRoundTrip_PreservesAllTypes()
    {
        // Arrange
        var data = new DataDictionary
        {
            { "string_value", "hello" },
            { "int_value", 42 },
            { "bool_value", true },
            { "decimal_value", 3.14m }
        };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Equal("hello", deserialized["string_value"]);
        Assert.Equal(42, deserialized["int_value"]);
        Assert.True(deserialized["bool_value"] as bool?);
    }

    [Fact]
    public void Deserialize_EmptyDataDictionaryAfterRoundTrip_PreservesEmptyState()
    {
        // Arrange
        var data = new DataDictionary();
        /* language=json */
        const string expectedJson = """{}""";

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.Equal(expectedJson, json);
        Assert.NotNull(deserialized);
        Assert.Empty(deserialized);
    }

    [Fact]
    public void Deserialize_UserInfoAfterRoundTrip_PreservesAllProperties()
    {
        // Arrange
        var original = new UserInfo("stj@test.com", "STJ Test User");
        var data = new DataDictionary { { "@user", original } };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        var result = deserialized.GetValue<UserInfo>("@user", _serializer);
        Assert.NotNull(result);
        Assert.Equal("stj@test.com", result.Identity);
        Assert.Equal("STJ Test User", result.Name);
    }

    [Fact]
    public void Deserialize_ErrorAfterRoundTrip_PreservesComplexStructure()
    {
        // Arrange
        var original = new Error
        {
            Message = "Test Exception",
            Type = "System.InvalidOperationException",
            Code = "ERR001",
            StackTrace =
            [
                new StackFrame
                {
                    Name = "TestMethod",
                    DeclaringNamespace = "TestNamespace",
                    DeclaringType = "TestClass",
                    LineNumber = 42
                }
            ]
        };
        var data = new DataDictionary { { "@error", original } };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        var result = deserialized.GetValue<Error>("@error", _serializer);
        Assert.NotNull(result);
        Assert.Equal("Test Exception", result.Message);
        Assert.Equal("System.InvalidOperationException", result.Type);
        Assert.Equal("ERR001", result.Code);
        Assert.NotNull(result.StackTrace);
        Assert.Single(result.StackTrace);
        Assert.Equal("TestMethod", result.StackTrace[0].Name);
        Assert.Equal(42, result.StackTrace[0].LineNumber);
    }

    [Fact]
    public void Deserialize_RequestInfoAfterRoundTrip_PreservesAllProperties()
    {
        // Arrange
        var original = new RequestInfo
        {
            HttpMethod = "POST",
            Path = "/api/events",
            Host = "api.example.com",
            Port = 443,
            IsSecure = true,
            ClientIpAddress = "192.168.1.1"
        };
        var data = new DataDictionary { { "@request", original } };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        var result = deserialized.GetValue<RequestInfo>("@request", _serializer);
        Assert.NotNull(result);
        Assert.Equal("POST", result.HttpMethod);
        Assert.Equal("/api/events", result.Path);
        Assert.Equal("api.example.com", result.Host);
        Assert.Equal(443, result.Port);
        Assert.True(result.IsSecure);
        Assert.Equal("192.168.1.1", result.ClientIpAddress);
    }

    [Fact]
    public void Deserialize_EnvironmentInfoAfterRoundTrip_PreservesAllProperties()
    {
        // Arrange
        var original = new EnvironmentInfo
        {
            MachineName = "TEST-MACHINE",
            ProcessorCount = 16,
            TotalPhysicalMemory = 32000000000L,
            OSName = "Windows",
            OSVersion = "10.0.19041"
        };
        var data = new DataDictionary { { "@environment", original } };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        var result = deserialized.GetValue<EnvironmentInfo>("@environment", _serializer);
        Assert.NotNull(result);
        Assert.Equal("TEST-MACHINE", result.MachineName);
        Assert.Equal(16, result.ProcessorCount);
        Assert.Equal(32000000000L, result.TotalPhysicalMemory);
        Assert.Equal("Windows", result.OSName);
    }

    [Fact]
    public void Deserialize_NestedErrorAfterRoundTrip_PreservesInnerError()
    {
        // Arrange
        var original = new Error
        {
            Message = "Outer exception",
            Type = "OuterException",
            Inner = new InnerError
            {
                Message = "Inner exception",
                Type = "InnerException"
            }
        };
        var data = new DataDictionary { { "@error", original } };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        var result = deserialized.GetValue<Error>("@error", _serializer);
        Assert.NotNull(result);
        Assert.Equal("Outer exception", result.Message);
        Assert.NotNull(result.Inner);
        Assert.Equal("Inner exception", result.Inner.Message);
        Assert.Equal("InnerException", result.Inner.Type);
    }

    [Fact]
    public void Deserialize_MixedDataTypesAfterRoundTrip_PreservesAllTypes()
    {
        // Arrange
        var data = new DataDictionary
        {
            { "@user", new UserInfo("user@test.com", "Test") },
            { "@version", "1.0.0" },
            { "count", 42 },
            { "enabled", true }
        };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);

        var userInfo = deserialized.GetValue<UserInfo>("@user", _serializer);
        Assert.NotNull(userInfo);
        Assert.Equal("user@test.com", userInfo.Identity);

        Assert.Equal("1.0.0", deserialized["@version"]);
        Assert.Equal(42, deserialized["count"]);
        Assert.True(deserialized["enabled"] as bool?);
    }

    [Fact]
    public void Deserialize_NestedDataDictionaryAfterRoundTrip_PreservesNestedData()
    {
        // Arrange
        var original = new UserInfo("user@test.com", "Test User")
        {
            Data = new DataDictionary
            {
                { "custom_field", "custom_value" },
                { "score", 100 }
            }
        };
        var data = new DataDictionary { { "@user", original } };

        // Act
        string? json = _serializer.SerializeToString(data);
        var deserialized = _serializer.Deserialize<DataDictionary>(json);

        // Assert
        Assert.NotNull(deserialized);
        var result = deserialized.GetValue<UserInfo>("@user", _serializer);
        Assert.NotNull(result);
        Assert.Equal("user@test.com", result.Identity);
        Assert.NotNull(result.Data);
        Assert.Equal("custom_value", result.Data["custom_field"]);
        Assert.Equal(100, result.Data["score"]);
    }

    [Fact]
    public void GetValue_DictionaryOfStringObject_DeserializesToTypedObject()
    {
        // Arrange - Simulates what ObjectToInferredTypesConverter produces after deserialization
        var dictionary = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            { "identity", "dict@test.com" },
            { "name", "Dictionary User" }
        };
        var data = new DataDictionary { { "@user", dictionary } };

        // Act
        var result = data.GetValue<UserInfo>("@user", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("dict@test.com", result.Identity);
        Assert.Equal("Dictionary User", result.Name);
    }

    [Fact]
    public void GetValue_ListOfObjects_DeserializesToTypedCollection()
    {
        // Arrange - Simulates array from ObjectToInferredTypesConverter
        var list = new List<object?>
        {
            new Dictionary<string, object?> { { "name", "Frame1" }, { "line_number", 10L } },
            new Dictionary<string, object?> { { "name", "Frame2" }, { "line_number", 20L } }
        };
        var data = new DataDictionary { { "frames", list } };

        // Act
        var result = data.GetValue<List<StackFrame>>("frames", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(2, result.Count);
        Assert.Equal("Frame1", result[0].Name);
        Assert.Equal(10, result[0].LineNumber);
        Assert.Equal("Frame2", result[1].Name);
        Assert.Equal(20, result[1].LineNumber);
    }

    [Fact]
    public void GetValue_SnakeCaseJsonString_DeserializesViaPrimarySerializer()
    {
        // Arrange — current-format snake_case data written by STJ
        var data = new DataDictionary
        {
            { Event.KnownDataKeys.EnvironmentInfo, """{"machine_name":"PROD-01","processor_count":8,"total_physical_memory":16384,"command_line":"dotnet run"}""" }
        };

        // Act
        var result = data.GetValue<EnvironmentInfo>(Event.KnownDataKeys.EnvironmentInfo, _serializer);

        // Assert — primary serializer handles snake_case correctly
        Assert.NotNull(result);
        Assert.Equal("PROD-01", result.MachineName);
        Assert.Equal(8, result.ProcessorCount);
        Assert.Equal(16384, result.TotalPhysicalMemory);
        Assert.Equal("dotnet run", result.CommandLine);
    }

    [Fact]
    public void GetValue_SnakeCaseDictionary_DeserializesViaPrimarySerializer()
    {
        // Arrange
        var dict = new Dictionary<string, object?>
        {
            { "machine_name", "DICT-01" },
            { "processor_count", 16L },
            { "total_physical_memory", 32768L },
            { "command_line", "app.exe --verbose" }
        };
        var data = new DataDictionary { { Event.KnownDataKeys.EnvironmentInfo, dict } };

        // Act
        var result = data.GetValue<EnvironmentInfo>(Event.KnownDataKeys.EnvironmentInfo, _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("DICT-01", result.MachineName);
        Assert.Equal(16, result.ProcessorCount);
        Assert.Equal(32768, result.TotalPhysicalMemory);
        Assert.Equal("app.exe --verbose", result.CommandLine);
    }

    // --- Legacy PascalCase bridge (V1 client / pre-STJ data) ---------------------------------
    // STJ's PropertyNameCaseInsensitive + SnakeCaseLower naming policy only handles case
    // differences ("Message" ↔ "message"). It cannot structurally match multi-word PascalCase
    // ("ClientIpAddress") against snake_case ("client_ip_address"). GetValue<T> normalizes
    // typed-property keys recursively to bridge the two formats while preserving
    // user-provided dictionary keys (Error.Data, QueryString, etc.) exactly as submitted.

    [Fact]
    public void GetValue_PascalCaseDictionaryWithRequestInfo_MapsMultiWordKeys()
    {
        // Arrange — simulates legacy V1 submission stored before STJ migration.
        var dict = new Dictionary<string, object?>
        {
            ["HttpMethod"] = "GET",
            ["ClientIpAddress"] = "10.0.0.1",
            ["IsSecure"] = true,
            ["UserAgent"] = "Test/1.0",
            ["Path"] = "/api/test"
        };
        var data = new DataDictionary { { "@request", dict } };

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("GET", result.HttpMethod);
        Assert.Equal("10.0.0.1", result.ClientIpAddress);
        Assert.True(result.IsSecure);
        Assert.Equal("Test/1.0", result.UserAgent);
        Assert.Equal("/api/test", result.Path);
    }

    [Fact]
    public void GetValue_PascalCaseDictionaryWithEnvironmentInfo_MapsMultiWordKeys()
    {
        // Arrange
        var dict = new Dictionary<string, object?>
        {
            ["MachineName"] = "LEGACY-MACHINE",
            ["ProcessorCount"] = 4,
            ["TotalPhysicalMemory"] = 8000000000L,
            ["OSName"] = "Windows",
            ["OSVersion"] = "10.0",
            ["CommandLine"] = "app.exe"
        };
        var data = new DataDictionary { { "@environment", dict } };

        // Act
        var result = data.GetValue<EnvironmentInfo>("@environment", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("LEGACY-MACHINE", result.MachineName);
        Assert.Equal(4, result.ProcessorCount);
        Assert.Equal(8000000000L, result.TotalPhysicalMemory);
        Assert.Equal("Windows", result.OSName);
        Assert.Equal("10.0", result.OSVersion);
        Assert.Equal("app.exe", result.CommandLine);
    }

    [Fact]
    public void GetValue_PascalCaseDictionaryWithErrorAndStackFrames_RecursesIntoTypedCollections()
    {
        // Arrange — nested typed model (StackFrame inside Error.StackTrace) with multi-word props.
        var dict = new Dictionary<string, object?>
        {
            ["Message"] = "Boom",
            ["Type"] = "System.Exception",
            ["TargetMethod"] = new Dictionary<string, object?>
            {
                ["Name"] = "DoWork",
                ["DeclaringNamespace"] = "MyApp",
                ["DeclaringType"] = "Worker"
            },
            ["StackTrace"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["Name"] = "DoWork",
                    ["DeclaringNamespace"] = "MyApp",
                    ["DeclaringType"] = "Worker",
                    ["LineNumber"] = 42
                }
            }
        };
        var data = new DataDictionary { { "@error", dict } };

        // Act
        var result = data.GetValue<Error>("@error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Boom", result.Message);
        Assert.NotNull(result.TargetMethod);
        Assert.Equal("DoWork", result.TargetMethod.Name);
        Assert.Equal("MyApp", result.TargetMethod.DeclaringNamespace);
        Assert.Equal("Worker", result.TargetMethod.DeclaringType);
        Assert.NotNull(result.StackTrace);
        Assert.Single(result.StackTrace);
        Assert.Equal(42, result.StackTrace[0].LineNumber);
    }

    [Fact]
    public void GetValue_PascalCaseDictionaryWithError_PreservesUserDataKeysExactly()
    {
        // Arrange — Error.Data is a free-form Dictionary<string, object> for user-provided data.
        // The PascalCase keys "SomeProp" and "AnotherKey" MUST survive extraction unchanged.
        var dict = new Dictionary<string, object?>
        {
            ["Message"] = "x",
            ["Type"] = "T",
            ["Data"] = new Dictionary<string, object?>
            {
                ["SomeProp"] = "SomeVal",
                ["AnotherKey"] = "AnotherVal",
                ["MixedCASE_key"] = "preserved"
            }
        };
        var data = new DataDictionary { { "@error", dict } };

        // Act
        var result = data.GetValue<Error>("@error", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Data);
        Assert.Equal("SomeVal", result.Data["SomeProp"]);
        Assert.Equal("AnotherVal", result.Data["AnotherKey"]);
        Assert.Equal("preserved", result.Data["MixedCASE_key"]);
    }

    [Fact]
    public void GetValue_PascalCaseDictionaryWithRequestInfo_PreservesQueryStringAndCookieKeys()
    {
        // Arrange — QueryString and Cookies are Dictionary<string, string>; keys are
        // user-supplied (URL params, cookie names) and MUST never be transformed.
        var dict = new Dictionary<string, object?>
        {
            ["HttpMethod"] = "GET",
            ["QueryString"] = new Dictionary<string, object?>
            {
                ["UserId"] = "42",
                ["category|root|13546"] = "outlet",
                ["MixedCASE"] = "kept"
            },
            ["Cookies"] = new Dictionary<string, object?>
            {
                ["SessionId"] = "abc123",
                ["XSRF-TOKEN"] = "xyz"
            }
        };
        var data = new DataDictionary { { "@request", dict } };

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("GET", result.HttpMethod);
        Assert.NotNull(result.QueryString);
        Assert.Equal("42", result.QueryString["UserId"]);
        Assert.Equal("outlet", result.QueryString["category|root|13546"]);
        Assert.Equal("kept", result.QueryString["MixedCASE"]);
        Assert.NotNull(result.Cookies);
        Assert.Equal("abc123", result.Cookies["SessionId"]);
        Assert.Equal("xyz", result.Cookies["XSRF-TOKEN"]);
    }

    [Fact]
    public void GetValue_MixedCaseDictionaryWithRequestInfo_HandlesBothFormatsTogether()
    {
        // Arrange — some keys snake_case, some PascalCase (mixed legacy + new data).
        var dict = new Dictionary<string, object?>
        {
            ["http_method"] = "POST",
            ["ClientIpAddress"] = "10.0.0.1",
            ["is_secure"] = true,
            ["UserAgent"] = "Mixed/1.0"
        };
        var data = new DataDictionary { { "@request", dict } };

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("POST", result.HttpMethod);
        Assert.Equal("10.0.0.1", result.ClientIpAddress);
        Assert.True(result.IsSecure);
        Assert.Equal("Mixed/1.0", result.UserAgent);
    }

    [Theory]
    [InlineData("client_ip_address", "ClientIpAddress")]
    [InlineData("ClientIpAddress", "client_ip_address")]
    [InlineData("CLIENT_IP_ADDRESS", "ClientIpAddress")]
    public void GetValue_DictionaryWithLegacyAndCurrentNames_PrefersCurrentNameAndKeepsSource(string firstName, string secondName)
    {
        // Arrange
        var frame = new Dictionary<string, object?> { ["name"] = "DoWork", ["LineNumber"] = 42 };
        var request = new Dictionary<string, object?>
        {
            ["http_method"] = "POST",
            [firstName] = firstName,
            [secondName] = secondName,
            ["UserAgent"] = "Mixed/1.0"
        };
        var data = new DataDictionary { { "@request", request }, { "frames", new List<object?> { frame } } };
        string sourceJson = _serializer.SerializeToString(data);

        // Act
        var result = data.GetValue<RequestInfo>("@request", _serializer);
        var frames = data.GetValue<List<StackFrame>>("frames", _serializer);

        // Assert
        Assert.Equal("client_ip_address", result?.ClientIpAddress, ignoreCase: true);
        Assert.Equal("POST", result?.HttpMethod);
        Assert.Equal("Mixed/1.0", result?.UserAgent);
        Assert.Equal(42, Assert.Single(frames ?? []).LineNumber);
        Assert.Equal(sourceJson, _serializer.SerializeToString(data));
    }

    [Theory]
    [InlineData("\"text\"", "text")]
    [InlineData("12.50", "12.50")]
    [InlineData("true", "true")]
    [InlineData("false", "false")]
    [InlineData("null", null)]
    [InlineData("{\"id\":1}", "{\"id\":1}")]
    public void GetValue_JsonDocumentAsString_ReturnsText(string json, string? expected)
    {
        // Arrange
        using var document = JsonDocument.Parse(json);
        var data = new DataDictionary { { "value", document } };

        // Act
        string? result = data.GetValue<string>("value", _serializer);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("""{"identity":"test@example.com","name":"Test User"}""", "test@example.com")]
    [InlineData("""{"identity":{"unexpected":true}}""", null)]
    public void GetValue_JsonElementOrNode_ReturnsValueOrDefault(string json, string? expectedIdentity)
    {
        // Arrange
        using var document = JsonDocument.Parse(json);
        var data = new DataDictionary { { "element", document.RootElement }, { "node", JsonNode.Parse(json) } };

        // Act
        var elementResult = data.GetValue<UserInfo>("element", _serializer);
        var nodeResult = data.GetValue<UserInfo>("node", _serializer);

        // Assert
        Assert.Equal(expectedIdentity, elementResult?.Identity);
        Assert.Equal(expectedIdentity, nodeResult?.Identity);
    }

    [Fact]
    public void GetValue_ValuesOfWrongType_ReturnDefault()
    {
        // Arrange
        var data = new DataDictionary
        {
            { "dictionary", new Dictionary<string, object?> { ["line_number"] = "not a number" } },
            { "list", new List<object?> { new Dictionary<string, object?> { ["line_number"] = "not a number" } } },
            { "json", """{"line_number":"not a number"}""" }
        };

        // Act
        var dictionaryResult = data.GetValue<StackFrame>("dictionary", _serializer);
        var listResult = data.GetValue<List<StackFrame>>("list", _serializer);
        var jsonResult = data.GetValue<StackFrame>("json", _serializer);

        // Assert
        Assert.Null(dictionaryResult);
        Assert.Null(listResult);
        Assert.Null(jsonResult);
    }

    [Fact]
    public void GetValue_TargetWithoutKnownProperties_KeepsNamesAsSubmitted()
    {
        // Arrange
        var data = new DataDictionary
        {
            { "untyped", new List<object?> { "first", "second" } },
            { "empty", new Dictionary<string, object?> { ["CustomName"] = "value" } }
        };

        // Act
        var untyped = data.GetValue<IEnumerable<object>>("untyped", _serializer);
        object[]? untypedArray = data.GetValue<object[]>("untyped", _serializer);
        var element = data.GetValue<JsonElement>("empty", _serializer);

        // Assert
        Assert.Equal(["first", "second"], untyped);
        Assert.Equal(2, untypedArray?.Length);
        Assert.Equal("value", element.GetProperty("CustomName").GetString());
    }
}
