using OhMyLockScreen.Shared.Abstractions.Services.Scripting;

namespace OhMyLockScreen.Shared.Models.Scripting;

public sealed record ScriptTypeRegistration(string Name, Type Type);

public sealed record ScriptGlobalRegistration(string Name, Func<IScriptExecutionContext, object?> Factory);

public sealed record ScriptOmlsExtensionRegistration(string Name, Func<IScriptExecutionContext, object?> Factory);
