using System.IO;
using System.Windows;
using System.Windows.Markup;

namespace DuquxianToolbox.Plugin.Organizer.Tests;

/// <summary>在 STA 线程上加载主题资源并实例化视图，确认 XAML、资源键与数据绑定模板都能正常解析。</summary>
public class OrganizerViewSmokeTests
{
    [Fact]
    public void OrganizerView_loads_with_app_theme_resources_and_renders_a_preview_plan()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        ws.MakeFile(Path.Combine(source, "IMG_0001.jpg"), MediaFixtures.SampleExifJpeg("2024:05:01 12:34:56"), new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));
        ws.MakeFile(Path.Combine(source, "clip.mp4"), MediaFixtures.SampleMp4(MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15));
        ws.MakeFile(Path.Combine(source, "notes.txt"), "skip");
        ws.MakeFile(Path.Combine(output, "2024", "2024-05-01.jpg"), "existing");

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                string repoRoot = FindRepoRoot();
                var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                System.Threading.SynchronizationContext.SetSynchronizationContext(
                    new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
                app.Resources.MergedDictionaries.Add(LoadDictionary(Path.Combine(repoRoot, "src", "DuquxianToolbox.App", "Themes", "Palette.Light.xaml")));
                app.Resources.MergedDictionaries.Add(LoadDictionary(Path.Combine(repoRoot, "src", "DuquxianToolbox.App", "Themes", "Controls.xaml")));

                var context = new TestToolContext(Path.Combine(ws.Root, "user-data"));
                var controller = new OrganizerController(context);
                controller.RegisterChosenDirectory("source", source);
                controller.RegisterChosenDirectory("output", output);

                var view = new OrganizerView(context);

                // 通过控制器走一遍扫描 → 预览，再把视图切换到预览阶段并让数据模板实际展开
                OrganizerPlan plan = controller.Scan(source, output);
                Assert.Equal(2, plan.Items.Count);

                InvokePrivate(view, "BuildRows", plan);
                InvokePrivate(view, "ResetFilterAndSearch");
                InvokePrivate(view, "UpdateSummary", plan);
                SetPrivateField(view, "_previewId", plan.PreviewId);
                SetPrivateField(view, "_plan", plan);
                SetPrivateField(view, "_phase", Enum.Parse(GetPrivateField(view, "_phase")!.GetType(), "Preview"));
                InvokePrivate(view, "UpdatePhase");

                var window = new Window { Content = view, Width = 1000, Height = 720, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
                window.Show();
                Pump();
                window.UpdateLayout();
                Pump();

                var list = (System.Windows.Controls.ListBox)view.FindName("PlanList");
                Assert.Equal(2, list.Items.Count);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)view.FindName("PreviewCard")).Visibility);
                var confirmText = (System.Windows.Controls.TextBlock)view.FindName("ConfirmButtonText");
                Assert.Contains("2 个文件", confirmText.Text);
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static ResourceDictionary LoadDictionary(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return (ResourceDictionary)XamlReader.Load(stream);
    }

    private static string FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "DuquxianToolbox.App", "Themes", "Controls.xaml")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("找不到仓库根目录");
    }

    private static void InvokePrivate(object target, string method, params object?[] args)
    {
        var info = target.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                   ?? throw new MissingMethodException(target.GetType().Name, method);
        info.Invoke(target, args);
    }

    private static void SetPrivateField(object target, string field, object? value)
    {
        var info = target.GetType().GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                   ?? throw new MissingFieldException(target.GetType().Name, field);
        info.SetValue(target, value);
    }

    private static object? GetPrivateField(object target, string field)
    {
        var info = target.GetType().GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                   ?? throw new MissingFieldException(target.GetType().Name, field);
        return info.GetValue(target);
    }
}
