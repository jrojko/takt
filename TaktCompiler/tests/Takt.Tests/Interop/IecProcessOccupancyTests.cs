using Takt.Compiler.Project;
using Takt.Interop.Mosaic;

namespace Takt.Tests.Interop;

public sealed class IecProcessOccupancyTests
{
    [Theory]
    [InlineData(false, 10, "", true)]
    [InlineData(false, 10, "\r\n  ", true)]
    [InlineData(false, 1, "", true)]
    [InlineData(false, 1, "\r\n  ", true)]
    [InlineData(true, 10, "", true)]
    [InlineData(true, 10, "\r\n  ", true)]
    [InlineData(true, 1, "", true)]
    [InlineData(true, 1, "\r\n  ", true)]
    [InlineData(true, 10, "\r\n  ", false)]
    [InlineData(false, 10, "\r\n  ", false)]
    public void Task_terminator_position_does_not_change_native_process_allocation(
        bool mcf, int process, string gap, bool bound)
    {
        var root = Directory.CreateTempSubdirectory("takt-iec-terminator-").FullName;
        try
        {
            var task = process == 1 ? "[Phase1]" : "[Task]";
            File.WriteAllText(Path.Combine(root, "main.takt"), $"program {{ {task} void Work() {{}} [Cycle] void Tick() {{}} }}");
            var binding = "PROGRAM Iec WITH IecTask : UserTask ();";
            var inactive = mcf ? $"; {binding}" : $"(* {binding} *)";
            var source = $"CONFIGURATION App\r\nRESOURCE CPM\r\nTASK IecTask(Number := {process}){gap};\r\n"
                + (bound ? binding : inactive) + "\r\nEND_RESOURCE\r\nEND_CONFIGURATION\r\n";
            File.WriteAllText(Path.Combine(root, mcf ? "App.mcf" : "user.st"), source);
            if (mcf) File.WriteAllText(Path.Combine(root, "App.PLC"), "[project]\r\n");
            var projectFile = Path.Combine(root, "main.taktproj");
            File.WriteAllText(projectFile, mcf
                ? """{"name":"Main","sources":["main.takt"],"mosaicProject":"."}"""
                : """{"name":"Main","sources":["main.takt"],"iecSources":["user.st"]}""");
            var project = TaktProject.Load(projectFile);
            Assert.Equal(bound, ProjectLoader.OccupiedIecProcesses(project).Contains(process));
            var (compilation, diagnostics) = ProjectLoader.Check(project);
            if (process == 1)
            {
                Assert.Contains(diagnostics, d => d.Code == "TK4028");
            }
            else
            {
                Assert.Empty(diagnostics);
                Assert.Contains(compilation!.ProcessMethods, method => method.Process == (bound ? 11 : 10));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Reads_only_bound_tasks_from_project_st_and_associated_mcf()
    {
        var root = Directory.CreateTempSubdirectory("takt-processes-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Mosaic"));
            File.WriteAllText(Path.Combine(root, "main.takt"), """
                program Main
                {
                    [Task] void First() {}
                    [Task] void Second() {}
                    [Task] void Third() {}
                    [Task] void Fourth() {}
                }
                """);
            File.WriteAllText(Path.Combine(root, "configuration.st"), """
                CONFIGURATION App
                  RESOURCE CPM
                    TASK StBound(Number := 12);
                    TASK StUnused(Number := 13);
                    PROGRAM Main WITH StBound : prgMain ();
                  END_RESOURCE
                END_CONFIGURATION
                (* TASK Comment(Number := 10); PROGRAM Fake WITH Comment : Fake (); *)
                """);
            File.WriteAllText(Path.Combine(root, "Mosaic", "App.PLC"), "[project]\n");
            File.WriteAllText(Path.Combine(root, "Mosaic", "App.mcf"), """
                CONFIGURATION App
                  RESOURCE CPM
                    TASK McfBound(Number := 14);
                    TASK McfUnused(Number := 15);
                    PROGRAM Main WITH McfBound : prgMain ();
                  END_RESOURCE
                END_CONFIGURATION
                """);
            var projectFile = Path.Combine(root, "main.taktproj");
            File.WriteAllText(projectFile, """
                {
                  "name": "Main",
                  "sources": ["main.takt"],
                  "iecSources": ["configuration.st"]
                }
                """);

            var project = TaktProject.Load(projectFile);
            var mosaic = Path.Combine(root, "Mosaic");
            var processes = ProjectLoader.OccupiedIecProcesses(project, mosaic);

            Assert.True(processes.SetEquals([12, 14]));
            Assert.DoesNotContain(13, processes);
            Assert.DoesNotContain(15, processes);
            var (compilation, diagnostics) = ProjectLoader.Check(project, mosaic);
            Assert.Empty(diagnostics);
            Assert.Equal(new[] { 10, 11, 13, 15 }, compilation!.ProcessMethods.Select(entry => entry.Process));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
