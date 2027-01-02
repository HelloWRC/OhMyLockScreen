using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;

var directory = Directory.CreateTempSubdirectory("OhMyLockScreen.Core.Tests.");
try
{
    Check(IAppHost.Host is null, "Unexpected application host.");
    CheckFiles(Path.Combine(directory.FullName, "settings.json"));
    CheckNullDocument(Path.Combine(directory.FullName, "nullable.json"));
    CheckConcurrentBackup(Path.Combine(directory.FullName, "shared-backup.json"));
    CheckAtomicSave(Path.Combine(directory.FullName, "concurrent.json"));
    CheckSerialization();
    CheckAliasConflict();
    Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "OhMyLockScreen.Shared"),
        "Core configuration loaded the UWP assembly.");
    Console.WriteLine("Core configuration checks passed without Shared or IHost.");
}
finally
{
    directory.Delete(recursive: true);
}

static void CheckFiles(string path)
{
    var settings = ConfigureFileHelper.LoadConfigUnWrapped<Settings>(path);
    Check(File.Exists(path) && !File.Exists(path + ".bak"), "Unexpected initial files.");
    settings.Value = 42;
    ConfigureFileHelper.SaveConfig(path, settings);
    Check(ConfigureFileHelper.CopyObject(settings) is { Value: 42 } copy && copy != settings, "Copy failed.");
    ConfigureFileHelper.LoadConfigUnWrapped<Settings>(path);
    File.WriteAllText(path, "{");
    Check(ConfigureFileHelper.LoadConfigUnWrapped<Settings>(path).Value == 42
        && File.ReadAllText(path) == File.ReadAllText(path + ".bak")
        && ConfigureFileHelper.Errors is [{ Level: 0, Critical: false }], "Backup recovery failed.");

    File.WriteAllText(path, "{");
    File.WriteAllText(path + ".bak", "[");
    Check(ConfigureFileHelper.LoadConfig<Settings>(path).Value == 0 && File.ReadAllText(path) == "{"
        && ConfigureFileHelper.Errors is [_, { Level: 1, Critical: true }], "Invalid backup was restored.");
}

static void CheckNullDocument(string path)
{
    const string valid = """{"Value":42}""";
    File.WriteAllText(path + ".bak", valid);
    File.WriteAllText(path, "null");
    Check(ConfigureFileHelper.LoadConfig<Settings>(path).Value == 42
        && File.ReadAllText(path + ".bak") == valid && File.ReadAllText(path) == valid,
        "A null document replaced valid settings and their backup.");

    File.WriteAllText(path, "{");
    File.WriteAllText(path + ".bak", "null");
    Check(ConfigureFileHelper.LoadConfig<Settings>(path).Value == 0 && File.ReadAllText(path) == "{",
        "A null backup was treated as a valid configuration.");
}

static void CheckConcurrentBackup(string path)
{
    const string good = """{"Value":42}""";
    var backup = path + ".bak";
    File.WriteAllText(path, good);
    File.WriteAllText(backup, """{"Value":11}""");
    using (var reader = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
    {
        Check(ConfigureFileHelper.LoadConfigUnWrapped<Settings>(path).Value == 42
            && ConfigureFileHelper.LoadConfigUnWrapped<Settings>(reader).Value == 11
            && File.ReadAllText(backup) == good, "Updating a backup exposed an incomplete snapshot to a reader.");
    }

    File.WriteAllText(path, "{");
    using var original = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    Check(ConfigureFileHelper.LoadConfigUnWrapped<Settings>(path).Value == 42
        && original.Length == 1 && File.ReadAllText(path) == good,
        "Recovering a configuration changed the file held by an existing reader.");
}

static void CheckAtomicSave(string path)
{
    ConfigureFileHelper.SaveConfig(path, new Settings { Value = 11 });
    using (var snapshot = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
    {
        ConfigureFileHelper.SaveConfig(path, new Settings { Value = 22 });
        Check(ConfigureFileHelper.LoadConfigUnWrapped<Settings>(snapshot).Value == 11, "An open reader lost its snapshot.");
    }

    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        try
        {
            ConfigureFileHelper.SaveConfig(path, new Settings { Value = 33 });
            if (OperatingSystem.IsWindows()) throw new InvalidOperationException("An exclusive replacement should fail.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Check(ConfigureFileHelper.LoadConfigUnWrapped<Settings>(path, false).Value == 22, "Replacement damaged the previous settings.");
        }
    }

    Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "A failed save left a partial file.");
}

static void CheckSerialization()
{
    static void Configure(JsonSerializerOptions options)
    {
        Check(options.Converters.Count == 0, "Converters accumulated across registrations.");
        options.Converters.Add(new JsonStringEnumConverter<DayOfWeek>());
    }

    ConfigureFileHelper.ConfigureSerialization(_ => { }, _ => true);
    Check(ConfigureFileHelper.CopyObject<Settings?>(null) is null, "Initial default policy was ignored.");
    ConfigureFileHelper.ConfigureSerialization(Configure, type => type == typeof(IContent));
    var version = AutoJsonPolymorphicRegistrationHelper.RegistrationVersion;
    for (var i = 0; i < 2; i++)
    {
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForCurrentAssembly();
        version++;
        Check(AutoJsonPolymorphicRegistrationHelper.RegistrationVersion == version
            && AutoJsonPolymorphicRegistrationHelper.TryResolveType(typeof(IContent), "sample", out var type)
            && type == typeof(Content), "Polymorphic registration failed.");
        Check(ConfigureFileHelper.CopyObject<IContent?>(null) is null
            && ConfigureFileHelper.CopyObject<Settings?>(null) is not null, "Default policy was lost.");
        foreach (var indented in new[] { false, true })
        {
            using var stream = new MemoryStream();
            stream.WriteByte(1);
            ConfigureFileHelper.SaveConfig<IContent>(stream, new Content(DayOfWeek.Friday), indented);
            var json = Encoding.UTF8.GetString(stream.ToArray()[1..]);
            using var doc = JsonDocument.Parse(json);
            Check(json.Contains('\n') == indented && doc.RootElement.GetProperty("$type").GetString() == "sample"
                && doc.RootElement.GetProperty("Day").GetString() == "Friday", "Unexpected JSON options.");
            stream.Position = 1;
            Check(ConfigureFileHelper.LoadConfigUnWrapped<IContent>(stream) is Content { Day: DayOfWeek.Friday }
                && stream.CanRead, "Stream round trip failed.");
        }
    }
}

static void CheckAliasConflict()
{
    // 在独立程序集里模拟第二个实现，避免干扰当前程序集的正常发现。
    var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ConflictingContent"), AssemblyBuilderAccess.Run);
    var type = assembly.DefineDynamicModule("Content").DefineType("OtherContent", TypeAttributes.Public);
    type.AddInterfaceImplementation(typeof(IContent));
    var constructor = typeof(AutoJsonTypeNameAttribute).GetConstructor([typeof(string)])!;
    type.SetCustomAttribute(new CustomAttributeBuilder(constructor, ["sample"]));
    type.CreateType();

    try
    {
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(assembly);
    }
    catch (InvalidOperationException error) when (error.Message.Contains("sample", StringComparison.Ordinal))
    {
        Check(AutoJsonPolymorphicRegistrationHelper.GetDerivedTypes(typeof(IContent))["sample"] == typeof(Content),
            "Alias conflict replaced the original type.");
        return;
    }

    throw new InvalidOperationException("Duplicate alias was accepted.");
}

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

internal sealed class Settings
{
    public int Value { get; set; }
}

[AutoJsonPolymorphic]
public interface IContent;

[AutoJsonTypeName("sample")]
internal sealed record Content(DayOfWeek Day) : IContent;
