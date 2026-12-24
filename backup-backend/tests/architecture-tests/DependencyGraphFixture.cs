using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace BackupPlatform.ArchitectureTests;

public sealed class DependencyGraphFixture : IAsyncLifetime
{
    public Dictionary<string, Dictionary<string, ProjectNode>> Graphs { get; } = new(StringComparer.Ordinal);

    public async Task InitializeAsync()
    {
        var root = FindSolutionDirectory();
        var projects = Directory.GetFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .ToArray();
        foreach (var configuration in new[] { "Debug", "Release" })
        {
            var graph = new Dictionary<string, ProjectNode>(StringComparer.Ordinal);
            foreach (var project in projects)
            {
                var node = await EvaluateProjectAsync(root, project, configuration);
                graph.Add(node.Name, node);
            }
            foreach (var node in graph.Values)
            {
                foreach (var dependency in node.References)
                {
                    Assert.True(graph.ContainsKey(dependency), $"{node.Name} references unknown project {dependency} ({configuration}).");
                }
            }
            Graphs.Add(configuration, graph);
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static HashSet<string> GetDependencies(Dictionary<string, ProjectNode> graph, string source)
    {
        var dependencies = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(graph[source].References);
        while (pending.TryPop(out var dependency))
        {
            if (!dependencies.Add(dependency))
            {
                continue;
            }
            foreach (var reference in graph[dependency].References)
            {
                pending.Push(reference);
            }
        }
        return dependencies;
    }

    private static string FindSolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BackupPlatform.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Architecture tests require the checkout containing BackupPlatform.sln.");
    }

    private static async Task<ProjectNode> EvaluateProjectAsync(string root, string project, string configuration)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("msbuild");
        startInfo.ArgumentList.Add(project);
        startInfo.ArgumentList.Add("-nologo");
        startInfo.ArgumentList.Add("-getItem:ProjectReference,PackageReference,FrameworkReference");
        startInfo.ArgumentList.Add("-getProperty:ProjectAssetsFile,TargetPath");
        startInfo.ArgumentList.Add($"-p:Configuration={configuration}");
        startInfo.ArgumentList.Add("-nodeReuse:false");
        startInfo.ArgumentList.Add("-p:UseSharedCompilation=false");
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start dotnet msbuild.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        string output, error;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            output = await outputTask.WaitAsync(timeout.Token);
            error = await errorTask.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"MSBuild evaluation timed out for {project}.");
        }
        Assert.True(process.ExitCode == 0, $"MSBuild evaluation failed for {project}: {output}{error}");
        using var document = JsonDocument.Parse(output);
        var references = document.RootElement.GetProperty("Items").GetProperty("ProjectReference")
            .EnumerateArray()
            .Select(item => Path.GetFileNameWithoutExtension(item.GetProperty("FullPath").GetString()
                ?? throw new InvalidDataException("ProjectReference has no FullPath.")))
            .ToArray();
        var assetsPath = document.RootElement.GetProperty("Properties").GetProperty("ProjectAssetsFile").GetString()
            ?? throw new InvalidDataException("ProjectAssetsFile was not evaluated.");
        if (!Path.IsPathRooted(assetsPath))
        {
            assetsPath = Path.Combine(Path.GetDirectoryName(project)!, assetsPath);
        }
        using var assets = JsonDocument.Parse(await File.ReadAllTextAsync(assetsPath));
        var packages = document.RootElement.GetProperty("Items").GetProperty("PackageReference")
            .EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!)
            .Concat(assets.RootElement.GetProperty("libraries").EnumerateObject()
                .Where(library => library.Value.GetProperty("type").GetString() == "package")
                .Select(library => library.Name.Split('/')[0]))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var frameworks = document.RootElement.GetProperty("Items").GetProperty("FrameworkReference")
            .EnumerateArray().Select(item => item.GetProperty("Identity").GetString()!)
            .Concat(assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject()
                .SelectMany(framework => framework.Value.TryGetProperty("frameworkReferences", out var frameworkReferences)
                    ? frameworkReferences.EnumerateObject().Select(reference => reference.Name)
                    : Enumerable.Empty<string>()))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var assemblies = Array.Empty<string>();
        var types = Array.Empty<string>();
        var assemblyFile = string.Empty;
        if (configuration == "Release")
        {
            var assemblyPath = document.RootElement.GetProperty("Properties").GetProperty("TargetPath").GetString()
                ?? throw new InvalidDataException("TargetPath was not evaluated.");
            if (!Path.IsPathRooted(assemblyPath))
            {
                assemblyPath = Path.Combine(Path.GetDirectoryName(project)!, assemblyPath);
            }
            Assert.True(File.Exists(assemblyPath), $"Build the Release solution before architecture tests; missing assembly: {assemblyPath}.");
            assemblyFile = assemblyPath;
            using var stream = File.OpenRead(assemblyPath);
            using var reader = new PEReader(stream);
            var metadata = reader.GetMetadataReader();
            assemblies = metadata.AssemblyReferences
                .Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name)).ToArray();
            types = metadata.TypeReferences.Select(handle =>
            {
                var reference = metadata.GetTypeReference(handle);
                return $"{metadata.GetString(reference.Namespace)}.{metadata.GetString(reference.Name)}";
            }).ToArray();
        }
        return new ProjectNode(Path.GetFileNameWithoutExtension(project), Path.GetRelativePath(root, project).Replace('\\', '/'),
            references, packages, frameworks, assemblies, types, assemblyFile);
    }
}

public sealed record ProjectNode(
    string Name,
    string RelativePath,
    string[] References,
    string[] Packages,
    string[] Frameworks,
    string[] Assemblies,
    string[] Types,
    string AssemblyPath = "");
