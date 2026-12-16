using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace Readme.Tests;

public class PackScenarioTests
{
    static string RepoRoot { get; } = FindRepoRoot();
    static string ScratchRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Temp", "grok-goal-c80e1987bd14", "implementer");
    // Scenarios restore into their own packages folder, never the user's global one.
    static string PackagesRoot { get; } = Path.Combine(ScratchRoot, "packages");

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Readme.slnx")) ||
                File.Exists(Path.Combine(dir.FullName, "readme.md")) && Directory.Exists(Path.Combine(dir.FullName, "src")))
                return dir.FullName;
            dir = dir.Parent;
        }

        // Fallback: src/Tests -> repo root
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }

    [Fact]
    public void SdkPack_ProcessesIncludes_IntoIntermediate_AndPackage()
    {
        var evidenceDir = Path.Combine(ScratchRoot, "sdk-pack-readme");
        Directory.CreateDirectory(evidenceDir);

        var work = PrepareScenario("SdkPack", evidenceDir);
        var packed = EnsureReadmePackage(evidenceDir);

        // Point scenario at locally packed Readme package via nuget.config + PackageReference
        InjectLocalFeedAndReference(work, packed, useNuGetizer: false);

        var packLog = Path.Combine(evidenceDir, "pack.log");
        var exit = RunDotnet($"pack \"{Path.Combine(work, "SdkPack.csproj")}\" -c Release -o \"{Path.Combine(work, "out")}\" -v:n", work, packLog);
        Assert.True(exit == 0, $"SDK pack failed. See {packLog}\n{File.ReadAllText(packLog)}");

        // Intermediate processed readme under BaseIntermediateOutputPath
        var intermediateReadme = Directory.GetFiles(Path.Combine(work, "obj"), "readme.md", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        Assert.True(intermediateReadme != null && File.Exists(intermediateReadme),
            "Expected processed readme under obj/ (BaseIntermediateOutputPath)");
        var intermediateContent = File.ReadAllText(intermediateReadme!);
        File.Copy(intermediateReadme!, Path.Combine(evidenceDir, "intermediate-readme.md"), overwrite: true);
        Assert.Contains("Intro body from include.", intermediateContent);
        Assert.Contains("Fragment-only content.", intermediateContent);
        Assert.DoesNotContain("Should not appear.", intermediateContent);
        Assert.DoesNotContain("<!-- include parts/intro.md -->\n\n<!-- include", intermediateContent); // expanded, not bare-only
        // Token replacement after includes
        Assert.Contains("Package **SdkPackReadmeSample** v1.0.0 (SdkPackProduct).", intermediateContent);
        Assert.DoesNotContain("$id$", intermediateContent);
        Assert.DoesNotContain("$version$", intermediateContent);
        Assert.DoesNotContain("$product$", intermediateContent);

        // nupkg contains processed readme
        var nupkg = Directory.GetFiles(Path.Combine(work, "out"), "*.nupkg").Single();
        File.Copy(nupkg, Path.Combine(evidenceDir, Path.GetFileName(nupkg)), overwrite: true);
        var packageReadme = ReadPackageEntry(nupkg, "readme.md");
        File.WriteAllText(Path.Combine(evidenceDir, "package-readme.md"), packageReadme);
        Assert.Contains("Intro body from include.", packageReadme);
        Assert.Contains("Fragment-only content.", packageReadme);
        Assert.DoesNotContain("Should not appear.", packageReadme);
        Assert.Contains("Package **SdkPackReadmeSample** v1.0.0 (SdkPackProduct).", packageReadme);

        // PackageReadmeFile metadata present in nuspec
        var nuspec = ReadPackageEntry(nupkg, "SdkPackReadmeSample.nuspec");
        File.WriteAllText(Path.Combine(evidenceDir, "package.nuspec"), nuspec);
        Assert.Contains("<readme>readme.md</readme>", nuspec, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<dependency id=\"Readme\"", nuspec, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NuGetizerPack_ProcessesIncludes_WithoutFatalConflict()
    {
        var evidenceDir = Path.Combine(ScratchRoot, "nugetizer-pack-readme");
        Directory.CreateDirectory(evidenceDir);

        var work = PrepareScenario("NuGetizerPack", evidenceDir);
        var packed = EnsureReadmePackage(evidenceDir);
        InjectLocalFeedAndReference(work, packed, useNuGetizer: true);

        var packLog = Path.Combine(evidenceDir, "pack.log");
        // Build first so NuGetizer has primary output to package (Pack alone can skip Build in some hosts).
        var buildLog = Path.Combine(evidenceDir, "build.log");
        var exit = RunDotnet($"build \"{Path.Combine(work, "NuGetizerPack.csproj")}\" -c Release -v:n", work, buildLog);
        Assert.True(exit == 0, $"NuGetizer build failed. See {buildLog}\n{File.ReadAllText(buildLog)}");
        exit = RunDotnet($"pack \"{Path.Combine(work, "NuGetizerPack.csproj")}\" -c Release -o \"{Path.Combine(work, "out")}\" -v:n", work, packLog);
        Assert.True(exit == 0, $"NuGetizer pack failed. See {packLog}\n{File.ReadAllText(packLog)}");

        var intermediateReadme = Directory.GetFiles(Path.Combine(work, "obj"), "readme.md", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (intermediateReadme != null)
        {
            File.Copy(intermediateReadme, Path.Combine(evidenceDir, "intermediate-readme.md"), overwrite: true);
            var intermediateContent = File.ReadAllText(intermediateReadme);
            Assert.Contains("Shared include for NuGetizer pack scenario.", intermediateContent);
        }

        var nupkg = Directory.GetFiles(Path.Combine(work, "out"), "*.nupkg").Single();
        File.Copy(nupkg, Path.Combine(evidenceDir, Path.GetFileName(nupkg)), overwrite: true);
        var packageReadme = ReadPackageEntry(nupkg, "readme.md");
        File.WriteAllText(Path.Combine(evidenceDir, "package-readme.md"), packageReadme);
        Assert.Contains("Shared include for NuGetizer pack scenario.", packageReadme);
        Assert.DoesNotContain("<!-- include shared.md -->\r\n\r\n<!-- include", packageReadme);
        // Include should be expanded (body present; bare-only include without body is a failure)
        Assert.True(
            packageReadme.Contains("Shared include for NuGetizer pack scenario."),
            "Package readme should contain expanded include body");

        // Same as NuGetizer: PackageReference Update PrivateAssets=all Pack=false must exclude
        // Readme from packed dependencies even when the project omits PrivateAssets.
        var nuspec = ReadPackageEntry(nupkg, "NuGetizerPackReadmeSample.nuspec");
        File.WriteAllText(Path.Combine(evidenceDir, "package.nuspec"), nuspec);
        Assert.DoesNotContain("<dependency id=\"Readme\"", nuspec, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SdkPack_PackReadmeFalse_PacksWithoutReadme_NoNU5039()
    {
        var evidenceDir = Path.Combine(ScratchRoot, "pack-readme-false");
        Directory.CreateDirectory(evidenceDir);

        var work = PrepareScenario("PackReadmeFalse", evidenceDir);
        var packed = EnsureReadmePackage(evidenceDir);
        InjectLocalFeedAndReference(work, packed, useNuGetizer: false);

        // Ensure PackReadme=false survives injection (csproj already has it; assert disk still has readme.md)
        Assert.True(File.Exists(Path.Combine(work, "readme.md")), "Scenario must have a project readme on disk");
        var csprojText = File.ReadAllText(Directory.GetFiles(work, "*.csproj").Single());
        Assert.Contains("PackReadme>false", csprojText);

        var packLog = Path.Combine(evidenceDir, "pack.log");
        var exit = RunDotnet(
            $"pack \"{Path.Combine(work, "PackReadmeFalse.csproj")}\" -c Release -o \"{Path.Combine(work, "out")}\" -v:n",
            work, packLog);
        Assert.True(exit == 0, $"SDK pack with PackReadme=false failed (NU5039?). See {packLog}\n{File.ReadAllText(packLog)}");
        File.Copy(packLog, Path.Combine(evidenceDir, "pack-success.log"), overwrite: true);

        var nupkg = Directory.GetFiles(Path.Combine(work, "out"), "*.nupkg").Single();
        File.Copy(nupkg, Path.Combine(evidenceDir, Path.GetFileName(nupkg)), overwrite: true);

        var entries = ZipEntries(nupkg);
        File.WriteAllLines(Path.Combine(evidenceDir, "nupkg-entries.txt"), entries);
        Assert.DoesNotContain(entries, e => e.Equals("readme.md", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.Equals("OSMFEULA.txt", StringComparison.Ordinal));

        var nuspec = ReadPackageEntry(nupkg, "PackReadmeFalseSample.nuspec");
        File.WriteAllText(Path.Combine(evidenceDir, "package.nuspec"), nuspec);
        Assert.DoesNotContain("<readme>", nuspec, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NU5039", File.ReadAllText(packLog), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NU5030", File.ReadAllText(packLog), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SdkPack_DoesNotClearPackOnLicenseOrOtherNoneItems()
    {
        var evidenceDir = Path.Combine(ScratchRoot, "sdk-pack-license");
        Directory.CreateDirectory(evidenceDir);

        var work = PrepareScenario("SdkPackLicense", evidenceDir);
        var packed = EnsureReadmePackage(evidenceDir);
        InjectLocalFeedAndReference(work, packed, useNuGetizer: false);

        var packLog = Path.Combine(evidenceDir, "pack.log");
        var exit = RunDotnet(
            $"pack \"{Path.Combine(work, "SdkPackLicense.csproj")}\" -c Release -o \"{Path.Combine(work, "out")}\" -v:n",
            work, packLog);
        Assert.True(exit == 0, $"SDK pack with license file failed (NU5030?). See {packLog}\n{File.ReadAllText(packLog)}");

        var nupkg = Directory.GetFiles(Path.Combine(work, "out"), "*.nupkg").Single();
        var entries = ZipEntries(nupkg);
        File.WriteAllLines(Path.Combine(evidenceDir, "nupkg-entries.txt"), entries);
        Assert.Contains(entries, e => e.Equals("OSMFEULA.txt", StringComparison.Ordinal));
        Assert.Contains(entries, e => e.Equals("NOTICE.txt", StringComparison.Ordinal));
        Assert.Contains(entries, e => e.Equals("readme.md", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("NU5030", File.ReadAllText(packLog), StringComparison.OrdinalIgnoreCase);

        var nuspec = ReadPackageEntry(nupkg, "SdkPackLicenseSample.nuspec");
        Assert.Contains("<license type=\"file\">OSMFEULA.txt</license>", nuspec, StringComparison.Ordinal);
    }

    [Fact]
    public void SdkPack_MultiTargeted_ProcessesReadme()
    {
        var evidenceDir = Path.Combine(ScratchRoot, "sdk-pack-multitarget");
        Directory.CreateDirectory(evidenceDir);

        var work = PrepareScenario("SdkPackMultiTarget", evidenceDir);
        var packed = EnsureReadmePackage(evidenceDir);
        InjectLocalFeedAndReference(work, packed, useNuGetizer: false);

        var packLog = Path.Combine(evidenceDir, "pack.log");
        var exit = RunDotnet($"pack \"{Path.Combine(work, "SdkPackMultiTarget.csproj")}\" -c Release -o \"{Path.Combine(work, "out")}\" -v:n", work, packLog);
        Assert.True(exit == 0, $"SDK pack (multi-targeted) failed. See {packLog}\n{File.ReadAllText(packLog)}");

        var nupkg = Directory.GetFiles(Path.Combine(work, "out"), "*.nupkg").Single();
        var entries = ZipEntries(nupkg);
        File.WriteAllLines(Path.Combine(evidenceDir, "nupkg-entries.txt"), entries);
        Assert.Contains(entries, e => e == "lib/netstandard2.0/SdkPackMultiTarget.dll");
        Assert.Contains(entries, e => e == "lib/net8.0/SdkPackMultiTarget.dll");
        Assert.Single(entries, e => e.Equals("readme.md", StringComparison.OrdinalIgnoreCase));

        var packageReadme = ReadPackageEntry(nupkg, "readme.md");
        File.WriteAllText(Path.Combine(evidenceDir, "package-readme.md"), packageReadme);
        Assert.Contains("Shared include for multi-targeted pack scenario.", packageReadme);
        Assert.Contains("Package **SdkPackMultiReadmeSample** v1.0.0 (SdkPackMultiProduct).", packageReadme);

        var nuspec = ReadPackageEntry(nupkg, "SdkPackMultiReadmeSample.nuspec");
        File.WriteAllText(Path.Combine(evidenceDir, "package.nuspec"), nuspec);
        Assert.Contains("<readme>readme.md</readme>", nuspec, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<dependency id=\"Readme\"", nuspec, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NuGetizerPack_MultiTargeted_ProcessesReadme()
    {
        var evidenceDir = Path.Combine(ScratchRoot, "nugetizer-pack-multitarget");
        Directory.CreateDirectory(evidenceDir);

        var work = PrepareScenario("NuGetizerPackMultiTarget", evidenceDir);
        var packed = EnsureReadmePackage(evidenceDir);
        InjectLocalFeedAndReference(work, packed, useNuGetizer: true);

        var buildLog = Path.Combine(evidenceDir, "build.log");
        var exit = RunDotnet($"build \"{Path.Combine(work, "NuGetizerPackMultiTarget.csproj")}\" -c Release -v:n", work, buildLog);
        Assert.True(exit == 0, $"NuGetizer build (multi-targeted) failed. See {buildLog}\n{File.ReadAllText(buildLog)}");

        var packLog = Path.Combine(evidenceDir, "pack.log");
        exit = RunDotnet($"pack \"{Path.Combine(work, "NuGetizerPackMultiTarget.csproj")}\" -c Release -o \"{Path.Combine(work, "out")}\" -v:n", work, packLog);
        Assert.True(exit == 0, $"NuGetizer pack (multi-targeted) failed. See {packLog}\n{File.ReadAllText(packLog)}");

        var nupkg = Directory.GetFiles(Path.Combine(work, "out"), "*.nupkg").Single();
        var entries = ZipEntries(nupkg);
        File.WriteAllLines(Path.Combine(evidenceDir, "nupkg-entries.txt"), entries);
        Assert.Contains(entries, e => e == "lib/netstandard2.0/NuGetizerPackMultiTarget.dll");
        Assert.Contains(entries, e => e == "lib/net8.0/NuGetizerPackMultiTarget.dll");
        Assert.Single(entries, e => e.Equals("readme.md", StringComparison.OrdinalIgnoreCase));

        var packageReadme = ReadPackageEntry(nupkg, "readme.md");
        File.WriteAllText(Path.Combine(evidenceDir, "package-readme.md"), packageReadme);
        Assert.Contains("Shared include for multi-targeted pack scenario.", packageReadme);
        Assert.Contains("Package **NuGetizerPackMultiReadmeSample** v1.0.0 (NuGetizerPackMultiProduct).", packageReadme);

        var nuspec = ReadPackageEntry(nupkg, "NuGetizerPackMultiReadmeSample.nuspec");
        File.WriteAllText(Path.Combine(evidenceDir, "package.nuspec"), nuspec);
        Assert.Contains("<readme>readme.md</readme>", nuspec, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<dependency id=\"Readme\"", nuspec, StringComparison.OrdinalIgnoreCase);
    }

    static IReadOnlyList<string> ZipEntries(string nupkg)
    {
        using var zip = ZipFile.OpenRead(nupkg);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    string PrepareScenario(string name, string evidenceDir)
    {
        var source = Path.Combine(RepoRoot, "src", "Tests", "Scenarios", name);
        Assert.True(Directory.Exists(source), $"Scenario source missing: {source}");

        var work = Path.Combine(evidenceDir, "work");
        if (Directory.Exists(work))
            Directory.Delete(work, recursive: true);
        CopyDirectory(source, work);
        return work;
    }

    sealed record PackedReadme(string FeedDir, string Version);

    PackedReadme EnsureReadmePackage(string evidenceDir)
    {
        var feed = Path.Combine(ScratchRoot, "local-feed");
        Directory.CreateDirectory(feed);

        var packLog = Path.Combine(evidenceDir, "readme-package-pack.log");
        // Also keep durable copy at plan path
        var globalPackLog = Path.Combine(ScratchRoot, "pack-readme-package.log");

        var project = Path.Combine(RepoRoot, "src", "Readme", "Readme.csproj");
        var exit = RunDotnet($"pack \"{project}\" -c Release -o \"{feed}\" -v:n", RepoRoot, packLog);
        File.Copy(packLog, globalPackLog, overwrite: true);
        Assert.True(exit == 0, $"Packing Readme package failed.\n{File.ReadAllText(packLog)}");

        // Pack twice for consistency check (plan: more than once)
        var packLog2 = Path.Combine(evidenceDir, "readme-package-pack-2.log");
        exit = RunDotnet($"pack \"{project}\" -c Release -o \"{feed}\" -v:n", RepoRoot, packLog2);
        Assert.True(exit == 0, $"Second pack of Readme package failed.\n{File.ReadAllText(packLog2)}");
        File.AppendAllText(globalPackLog, "\n--- second pack ---\n" + File.ReadAllText(packLog2));

        // CI may stamp prerelease labels (e.g. 42.42.0-pr4.5); use whatever was packed.
        var nupkg = Directory.GetFiles(feed, "Readme*.nupkg")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        Assert.True(nupkg != null, $"No Readme*.nupkg in {feed}");
        var fileName = Path.GetFileNameWithoutExtension(nupkg!);
        Assert.True(fileName.StartsWith("Readme.", StringComparison.OrdinalIgnoreCase),
            $"Unexpected package file name: {fileName}");
        var version = fileName.Substring("Readme.".Length);
        File.WriteAllText(Path.Combine(evidenceDir, "readme-package-version.txt"), version);

        // Local packs always reuse the same version: drop the copy restore extracted from an
        // earlier pack so scenarios test the package just built.
        var extracted = Path.Combine(PackagesRoot, "readme", version.ToLowerInvariant());
        if (Directory.Exists(extracted))
            Directory.Delete(extracted, recursive: true);

        // Package itself must be marked as a development dependency in the nuspec.
        var readmeNuspec = ReadPackageEntry(nupkg!, "Readme.nuspec");
        File.WriteAllText(Path.Combine(evidenceDir, "readme-package.nuspec"), readmeNuspec);
        Assert.Contains("<developmentDependency>true</developmentDependency>", readmeNuspec, StringComparison.OrdinalIgnoreCase);

        return new PackedReadme(feed, version);
    }

    static void InjectLocalFeedAndReference(string projectDir, PackedReadme packed, bool useNuGetizer)
    {
        // Clear packageSourceMapping so the local feed is considered (user-level mapping
        // would otherwise ignore unmapped sources).
        var nugetConfig = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{PackagesRoot}" />
              </config>
              <packageSources>
                <clear />
                <add key="local" value="{packed.FeedDir}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <clear />
                <packageSource key="local">
                  <package pattern="Readme" />
                  <package pattern="Readme.*" />
                </packageSource>
                <packageSource key="nuget.org">
                  <package pattern="*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """;
        File.WriteAllText(Path.Combine(projectDir, "nuget.config"), nugetConfig);

        var csprojPath = Directory.GetFiles(projectDir, "*.csproj").Single();
        var csproj = File.ReadAllText(csprojPath);

        // Isolate from repo Directory.Build.*
        File.WriteAllText(Path.Combine(projectDir, "Directory.Build.props"), "<Project />");
        File.WriteAllText(Path.Combine(projectDir, "Directory.Build.targets"), "<Project />");

        if (!csproj.Contains("PackageReference Include=\"Readme\""))
        {
            // NuGetizer: omit PrivateAssets on purpose, build/Readme.targets must set it.
            // SDK Pack reads restore output, which never sees that, so reference it as documented.
            var privateAssets = useNuGetizer ? "" : " PrivateAssets=\"all\"";
            var packageRef = $"""
                  <ItemGroup>
                    <PackageReference Include="Readme" Version="{packed.Version}"{privateAssets} />
                  </ItemGroup>
                </Project>
                """;
            csproj = csproj.Replace("</Project>", packageRef);
        }

        // Ensure SDK Pack scenarios do not pull NuGetizer via transitive means
        if (!useNuGetizer)
        {
            // Force classic pack targets
            if (!csproj.Contains("ImportNuGetBuildTasksPackTargetsFromSdk"))
            {
                csproj = csproj.Replace("</PropertyGroup>",
                    "    <ImportNuGetBuildTasksPackTargetsFromSdk>true</ImportNuGetBuildTasksPackTargetsFromSdk>\n  </PropertyGroup>");
            }
        }

        File.WriteAllText(csprojPath, csproj);
    }

    static int RunDotnet(string args, string workingDir, string logPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = args,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // A reused MSBuild node inherits the redirected stdout and keeps ReadToEnd blocked forever
        // (multi-targeted builds spawn such nodes for the parallel inner builds).
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        File.WriteAllText(logPath, $"$ dotnet {args}\nexit={p.ExitCode}\n\n{stdout}\n{stderr}");
        return p.ExitCode;
    }

    static string ReadPackageEntry(string nupkgPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(nupkgPath);
        var entry = zip.Entries.FirstOrDefault(e =>
            e.FullName.Equals(entryName, StringComparison.OrdinalIgnoreCase) ||
            e.Name.Equals(entryName, StringComparison.OrdinalIgnoreCase));
        Assert.True(entry != null, $"Entry '{entryName}' not found in {nupkgPath}. Entries: {string.Join(", ", zip.Entries.Select(e => e.FullName))}");
        using var stream = entry!.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
