namespace LauncherVI;

// Only the source of a change can publish it.
internal interface IModuleNotifications<out T>
{
    void Subscribe(ModuleLifetime receiver, string operation, Action<T> handle);
}

// An in-flight operation may finish after stop, without acquiring permission to start other work.
internal interface IModuleCompletion
{
    Task CompleteAsync(string name, Func<Task> work);
    Task ObserveAsync(string name, Task work);
}

// Only fixed operation names and exception types cross the diagnostics boundary.
internal readonly record struct ModuleFault(ModuleId? Module, string Operation, string ExceptionType);
internal readonly record struct ModuleHealth(ModuleId? Module, int Started, int Failures, ModuleFault? LastFailure);
