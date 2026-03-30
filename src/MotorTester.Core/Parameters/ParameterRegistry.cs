namespace MotorTester.Core.Parameters;

/// <summary>运行时参数注册表，从 CSV 文件加载</summary>
public static class ParameterRegistry
{
    /// <summary>当前生效的参数列表（可被 EDS 导入替换）</summary>
    public static IReadOnlyList<ParameterDefinition> Current { get; private set; } = [];

    /// <summary>当前参数列表是否由参数管理中的 EDS 导入生成</summary>
    public static bool IsImportedFromEds { get; private set; }

    /// <summary>从 CSV 文件加载参数表，失败时抛出异常</summary>
    public static void LoadFromCsv(string filePath)
    {
        Current = CsvParameterParser.Parse(filePath);
        IsImportedFromEds = false;
    }

    /// <summary>用 EDS 导入的参数列表替换当前注册表</summary>
    public static void Replace(IReadOnlyList<ParameterDefinition> definitions)
    {
        Current = definitions;
        IsImportedFromEds = true;
    }
}
