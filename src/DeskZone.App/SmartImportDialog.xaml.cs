using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using DeskZone.Core.Models;
using DeskZone.Shell;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Ellipse = System.Windows.Shapes.Ellipse;
using Point = System.Windows.Point;
using ShapePath = System.Windows.Shapes.Path;

namespace DeskZone.App;

/// <summary>
/// 智能导入的确认、结果、撤销结果和同名冲突窗口。
/// 统一使用与主面板一致的蓝白视觉，替代系统 MessageBox 的灰白样式。
/// </summary>
public partial class SmartImportDialog : Window
{
    private static readonly SolidColorBrush Ink = MakeBrush(0x0B, 0x24, 0x47);
    private static readonly SolidColorBrush BodyText = MakeBrush(0x3D, 0x50, 0x68);
    private static readonly SolidColorBrush Muted = MakeBrush(0x6A, 0x7C, 0x92);
    private static readonly SolidColorBrush Faint = MakeBrush(0x7A, 0x8C, 0xA3);
    private static readonly SolidColorBrush Line = MakeBrush(0xE4, 0xEE, 0xF9);
    private static readonly SolidColorBrush Surface = MakeBrush(0xF7, 0xFB, 0xFF);
    private static readonly SolidColorBrush Brand = MakeBrush(0x12, 0x6F, 0xF7);
    private static readonly Color BrandColor = Color.FromRgb(0x12, 0x6F, 0xF7);
    private static readonly Color CyanColor = Color.FromRgb(0x1D, 0xA4, 0xF4);
    private static readonly Color GreenColor = Color.FromRgb(0x17, 0xA6, 0x73);
    private static readonly Color AmberColor = Color.FromRgb(0xD4, 0x88, 0x06);
    private static readonly Color RedColor = Color.FromRgb(0xD9, 0x53, 0x4F);
    private static readonly Color GrayColor = Color.FromRgb(0x8A, 0x9B, 0xB0);

    public bool UndoRequested { get; private set; }

    public bool ApplyToAllRequested { get; private set; }

    private System.Windows.Controls.CheckBox? _applyAllCheckBox;

    public SmartImportDialog()
    {
        InitializeComponent();
        MaxHeight = Math.Max(560, SystemParameters.WorkArea.Height * 0.92);
        BodyScroll.MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height * 0.55);
        SourceInitialized += (_, _) => ApplyWorkAreaLimits();
    }

    public static SmartImportDialog CreateConfirm()
    {
        var dialog = new SmartImportDialog();
        dialog.ConfigureConfirm();
        return dialog;
    }

    public static SmartImportDialog CreateResult(SmartImportResult result, bool canUndo)
    {
        var dialog = new SmartImportDialog();
        dialog.ConfigureResult(result, canUndo);
        return dialog;
    }

    public static SmartImportDialog CreateUndoResult(ManagedMoveUndoResult result)
    {
        var dialog = new SmartImportDialog();
        dialog.ConfigureUndoResult(result);
        return dialog;
    }

    public static SmartImportDialog CreateConflict(DuplicateNameConflict conflict, string backupDirectory)
    {
        var dialog = new SmartImportDialog();
        dialog.ConfigureConflict(conflict, backupDirectory);
        return dialog;
    }

    public static bool ShowConfirm(Window owner)
    {
        var dialog = CreateConfirm();
        Prepare(dialog, owner);
        return dialog.ShowDialog() == true;
    }

    public static bool ShowResult(Window owner, SmartImportResult result, bool canUndo)
    {
        var dialog = CreateResult(result, canUndo);
        Prepare(dialog, owner);
        dialog.ShowDialog();
        return dialog.UndoRequested;
    }

    public static void ShowUndoResult(Window owner, ManagedMoveUndoResult result)
    {
        var dialog = CreateUndoResult(result);
        Prepare(dialog, owner);
        dialog.ShowDialog();
    }

    public static DuplicateNameDecision ShowConflict(
        Window owner,
        DuplicateNameConflict conflict,
        string backupDirectory,
        out bool applyToAll)
    {
        var dialog = CreateConflict(conflict, backupDirectory);
        Prepare(dialog, owner);
        var overwrite = dialog.ShowDialog() == true;
        applyToAll = dialog.ApplyToAllRequested;
        return overwrite ? DuplicateNameDecision.Overwrite : DuplicateNameDecision.Skip;
    }

    private static void Prepare(SmartImportDialog dialog, Window owner)
    {
        if (owner is not null && owner.IsVisible)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        var screen = GetCurrentScreen();
        if (screen is null || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var toDip = GetDeviceToDipTransform();
        var topLeft = toDip.Transform(new Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
        var bottomRight = toDip.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));

        if (Left < topLeft.X)
        {
            Left = topLeft.X + 8;
        }

        if (Top < topLeft.Y)
        {
            Top = topLeft.Y + 8;
        }

        if (Left + ActualWidth > bottomRight.X)
        {
            Left = Math.Max(topLeft.X + 8, bottomRight.X - ActualWidth - 8);
        }

        if (Top + ActualHeight > bottomRight.Y)
        {
            Top = Math.Max(topLeft.Y + 8, bottomRight.Y - ActualHeight - 8);
        }
    }

    private void ApplyWorkAreaLimits()
    {
        var screen = GetCurrentScreen();
        if (screen is null)
        {
            return;
        }

        var toDip = GetDeviceToDipTransform();
        var height = toDip.Transform(new Point(0, screen.WorkingArea.Height)).Y;
        MaxHeight = Math.Max(520, height * 0.92);
        BodyScroll.MaxHeight = Math.Max(220, height * 0.52);
    }

    private System.Windows.Forms.Screen? GetCurrentScreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        return handle != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(handle)
            : System.Windows.Forms.Screen.PrimaryScreen;
    }

    private Matrix GetDeviceToDipTransform()
    {
        return PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ConfigureConfirm()
    {
        Title = "智能导入";
        HeaderTitle.Text = "智能导入";
        HeaderBadge.Visibility = Visibility.Collapsed;

        BodyPanel.Children.Clear();
        AddIntro("将桌面顶层的文件按名称归入已有分类。");
        AddFeature("IconSparkle", "自动匹配分类", BrandColor);
        AddFeature("IconFolder", "未匹配放入「其他」", CyanColor);
        AddFeature("IconUndo", "导入后可撤销", GreenColor);
        AddNotice(
            "正在使用的文件可能无法移动；覆盖已有项目后无法自动撤销。",
            NoticeKind.Warn);

        ConfigureFooter(
            CreateButton("取消", ButtonKind.Ghost, Close, isCancel: true),
            CreateButton("开始导入", ButtonKind.Primary, () => DialogResult = true, isDefault: true));
    }

    private void ConfigureResult(SmartImportResult result, bool canUndo)
    {
        var moved = result.MovedCount;
        var skipped = result.SkippedCount;
        var undoable = result.UndoableMoved;
        var nonUndoable = result.NonUndoableMoved;
        var failures = result.Failures.Count;

        Title = "智能导入结果";
        HeaderBadge.Visibility = Visibility.Visible;
        if (moved > 0)
        {
            HeaderTitle.Text = "整理完成";
            HeaderBadgeText.Text = "已完成";
        }
        else if (result.CandidateCount == 0)
        {
            HeaderTitle.Text = "桌面很干净";
            HeaderBadgeText.Text = "已扫描";
        }
        else if (failures > 0)
        {
            HeaderTitle.Text = "部分项目未完成";
            HeaderBadgeText.Text = "已扫描";
        }
        else
        {
            HeaderTitle.Text = "没有移动项目";
            HeaderBadgeText.Text = "已扫描";
        }

        BodyPanel.Children.Clear();
        if (result.CandidateCount == 0)
        {
            AddEmptyState("IconSparkle", "桌面没有可导入的项目", "新建分类后，桌面上的文件就能按名称自动归类。");
        }
        else
        {
            var stats = new List<StatItem>
            {
                new(moved.ToString(), "已归类", BrandColor),
                new(skipped.ToString(), "同名跳过", GrayColor)
            };
            if (undoable > 0)
            {
                stats.Add(new StatItem(undoable.ToString(), "可撤销", GreenColor));
            }
            else if (failures > 0)
            {
                stats.Add(new StatItem(failures.ToString(), "未完成", AmberColor));
            }
            else if (nonUndoable > 0)
            {
                stats.Add(new StatItem(nonUndoable.ToString(), "覆盖项", AmberColor));
            }
            else
            {
                stats.Add(new StatItem("0", "可撤销", GrayColor));
            }

            AddStats(stats);

            var movedCategories = result.Categories.Where(category => category.MovedCount > 0).ToArray();
            if (movedCategories.Length > 0)
            {
                AddSectionTitle("归类明细");
                var index = 0;
                foreach (var category in movedCategories)
                {
                    AddCategoryRow(category.CategoryName, category.MovedCount, index++);
                }
            }

            if (nonUndoable > 0)
            {
                AddNotice(
                    $"{nonUndoable} 项覆盖了已有项目，原文件已保存在「覆盖备份」，无法自动撤销。",
                    NoticeKind.Warn);
            }

            if (failures > 0)
            {
                AddSectionTitle($"未能完成（{failures}）");
                AddFailureList(result.Failures);
            }
        }

        var buttons = new List<Button>();
        if (canUndo && undoable > 0)
        {
            buttons.Add(CreateButton("撤销这次导入", ButtonKind.Secondary, () =>
            {
                UndoRequested = true;
                DialogResult = true;
            }));
        }

        buttons.Add(CreateButton("完成", ButtonKind.Primary, () => DialogResult = false, isDefault: true, isCancel: true));
        ConfigureFooter(buttons.ToArray());
    }

    private void ConfigureUndoResult(ManagedMoveUndoResult result)
    {
        Title = "撤销智能导入";
        HeaderBadge.Visibility = Visibility.Visible;

        var failures = result.Failures.Count;
        if (failures == 0)
        {
            HeaderTitle.Text = "撤销完成";
            HeaderBadgeText.Text = "已恢复";
        }
        else
        {
            HeaderTitle.Text = "撤销完成，部分未恢复";
            HeaderBadgeText.Text = "需处理";
        }

        BodyPanel.Children.Clear();
        if (result.Restored == 0 && failures == 0)
        {
            AddEmptyState("IconUndo", "没有需要恢复的项目", string.Empty);
        }
        else
        {
            var stats = new List<StatItem>
            {
                new(result.Restored.ToString(), "已恢复", GreenColor),
                new(failures.ToString(), "未恢复", failures > 0 ? AmberColor : GrayColor)
            };
            AddStats(stats);

            if (failures > 0)
            {
                AddNotice(
                    $"{failures} 个项目未能恢复，通常是桌面原位置已有同名文件。",
                    NoticeKind.Warn);
                AddFailureList(result.Failures);
            }
        }

        ConfigureFooter(CreateButton("完成", ButtonKind.Primary, () => DialogResult = false, isDefault: true, isCancel: true));
    }

    private void ConfigureConflict(DuplicateNameConflict conflict, string backupDirectory)
    {
        Title = "发现同名项目";
        HeaderTitle.Text = "发现同名项目";
        HeaderBadge.Visibility = Visibility.Visible;
        HeaderBadgeText.Text = "需要选择";
        ApplyToAllRequested = false;
        _applyAllCheckBox = null;

        BodyPanel.Children.Clear();
        AddIntro($"分类「{conflict.CategoryName}」中已经有同名项目。");
        var sourceCommand = WindowsShortcutTargetResolver.TryReadCommand(conflict.SourcePath, out var source)
            ? source
            : string.Empty;
        var destinationCommand = WindowsShortcutTargetResolver.TryReadCommand(conflict.DestinationPath, out var destination)
            ? destination
            : string.Empty;

        AddCaption("来源");
        AddPathCard(conflict.SourcePath, sourceCommand);
        AddCaption("已有");
        AddPathCard(conflict.DestinationPath, destinationCommand);

        var replacement = conflict.SourceIsDirectory || conflict.DestinationIsDirectory
            ? "文件夹会整体替换，不会合并。"
            : "同名项目会被整体替换。";
        AddNotice(
            $"{replacement}原项目保存在「{backupDirectory}」，无法自动撤销。",
            NoticeKind.Danger);

        ConfigureFooter(
            CreateButton("跳过", ButtonKind.Secondary, () => CompleteConflict(false), isDefault: true, isCancel: true),
            CreateButton("覆盖", ButtonKind.Danger, () => CompleteConflict(true)));
        AddApplyAllChoice();
    }

    private void AddApplyAllChoice()
    {
        _applyAllCheckBox = new System.Windows.Controls.CheckBox
        {
            Content = "对后续同名项目都使用本次选择",
            Style = (Style)FindResource("ConflictCheckBox"),
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
            ToolTip = "勾选后，本次导入中后续同名项目不再逐个询问，统一按这次选择的“跳过”或“覆盖”处理。"
        };
        FooterOptionsPanel.Children.Add(_applyAllCheckBox);
        FooterOptionsPanel.Visibility = Visibility.Visible;
    }

    private void CompleteConflict(bool overwrite)
    {
        ApplyToAllRequested = _applyAllCheckBox?.IsChecked == true;
        DialogResult = overwrite;
    }

    private void ConfigureFooter(params Button[] buttons)
    {
        FooterOptionsPanel.Children.Clear();
        FooterOptionsPanel.Visibility = Visibility.Collapsed;
        FooterPanel.Children.Clear();
        for (var index = 0; index < buttons.Length; index++)
        {
            buttons[index].Margin = new Thickness(0, 0, index == buttons.Length - 1 ? 0 : 8, 0);
            FooterPanel.Children.Add(buttons[index]);
        }
    }

    private Button CreateButton(
        string text,
        ButtonKind kind,
        Action action,
        bool isDefault = false,
        bool isCancel = false)
    {
        var styleKey = kind switch
        {
            ButtonKind.Primary => "PrimaryButton",
            ButtonKind.Secondary => "SecondaryButton",
            ButtonKind.Danger => "DangerButton",
            _ => "GhostButton"
        };
        var button = new Button
        {
            Content = text,
            Style = (Style)FindResource(styleKey),
            IsDefault = isDefault,
            IsCancel = isCancel,
            MinWidth = kind == ButtonKind.Primary ? 96 : 82
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void AddIntro(string text)
    {
        BodyPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = BodyText,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21,
            Margin = new Thickness(0, 0, 0, 16)
        });
    }

    private void AddFeature(string iconKey, string title, Color accent)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0x16, accent.R, accent.G, accent.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 12, 0),
            Child = CreateIconPath(iconKey, accent, 16, 1.6)
        };
        row.Children.Add(icon);

        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ink
        });
        Grid.SetColumn(copy, 1);
        row.Children.Add(copy);
        BodyPanel.Children.Add(row);
    }

    private void AddStats(IReadOnlyList<StatItem> stats)
    {
        if (stats.Count == 0)
        {
            return;
        }

        var grid = new UniformGrid
        {
            Columns = Math.Min(3, stats.Count),
            Margin = new Thickness(0, 0, 0, 14)
        };
        for (var index = 0; index < stats.Count; index++)
        {
            var stat = stats[index];
            var card = new Border
            {
                Background = Surface,
                BorderBrush = Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11, 14, 10),
                Margin = new Thickness(0, 0, index == stats.Count - 1 ? 0 : 8, 0)
            };
            var copy = new StackPanel();
            copy.Children.Add(new TextBlock
            {
                Text = stat.Value,
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(stat.Accent),
                LineHeight = 28
            });
            copy.Children.Add(new TextBlock
            {
                Text = stat.Label,
                FontSize = 11,
                Foreground = Muted,
                Margin = new Thickness(0, 2, 0, 0)
            });
            card.Child = copy;
            grid.Children.Add(card);
        }

        BodyPanel.Children.Add(grid);
    }

    private void AddSectionTitle(string text)
    {
        BodyPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Faint,
            Margin = new Thickness(2, 4, 0, 8)
        });
    }

    private void AddCaption(string text)
    {
        BodyPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Faint,
            Margin = new Thickness(2, 0, 0, 5)
        });
    }

    private void AddCategoryRow(string name, int count, int index)
    {
        var palette = new[] { BrandColor, CyanColor, GreenColor, AmberColor, Color.FromRgb(0x8B, 0x5C, 0xF6) };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(palette[index % palette.Length]),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(dot);

        var label = new TextBlock
        {
            Text = name,
            FontSize = 12,
            Foreground = Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        var pill = new Border
        {
            Background = MakeBrush(0xEA, 0xF2, 0xFF),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{count} 个",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brand
            }
        };
        Grid.SetColumn(pill, 2);
        row.Children.Add(pill);

        BodyPanel.Children.Add(new Border
        {
            Background = MakeBrush(0xFB, 0xFD, 0xFF),
            BorderBrush = MakeBrush(0xED, 0xF4, 0xFB),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = row
        });
    }

    private void AddPathCard(string path, string command)
    {
        var copy = new StackPanel();
        copy.Children.Add(new TextBlock
        {
            Text = path,
            FontSize = 11.5,
            Foreground = MakeBrush(0x27, 0x41, 0x5F),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        });
        if (!string.IsNullOrWhiteSpace(command))
        {
            copy.Children.Add(new TextBlock
            {
                Text = $"启动：{command}",
                FontSize = 11,
                Foreground = Faint,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 16,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        BodyPanel.Children.Add(new Border
        {
            Background = MakeBrush(0xF8, 0xFB, 0xFF),
            BorderBrush = MakeBrush(0xE7, 0xF1, 0xFB),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 12),
            Child = copy
        });
    }

    private void AddNotice(string text, NoticeKind kind)
    {
        var colors = kind switch
        {
            NoticeKind.Warn => new NoticeColors(
                MakeBrush(0xFF, 0xF9, 0xEC),
                MakeBrush(0xF2, 0xD9, 0xA8),
                MakeBrush(0xC9, 0x8A, 0x00),
                MakeBrush(0x7A, 0x5A, 0x12)),
            NoticeKind.Danger => new NoticeColors(
                MakeBrush(0xFF, 0xF3, 0xF2),
                MakeBrush(0xF3, 0xCB, 0xC7),
                MakeBrush(0xD9, 0x53, 0x4F),
                MakeBrush(0x8E, 0x3A, 0x35)),
            NoticeKind.Success => new NoticeColors(
                MakeBrush(0xF1, 0xFB, 0xF6),
                MakeBrush(0xCB, 0xEB, 0xDC),
                MakeBrush(0x17, 0xA6, 0x73),
                MakeBrush(0x23, 0x6B, 0x50)),
            _ => new NoticeColors(
                MakeBrush(0xF3, 0xF8, 0xFF),
                MakeBrush(0xDD, 0xEB, 0xFA),
                MakeBrush(0x12, 0x6F, 0xF7),
                MakeBrush(0x3D, 0x5A, 0x7A))
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = CreateIconPath("IconAlert", colors.Accent.Color, 14, 1.8);
        icon.Margin = new Thickness(0, 1, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        grid.Children.Add(icon);

        var copy = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            Foreground = colors.Text,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        };
        Grid.SetColumn(copy, 1);
        grid.Children.Add(copy);

        BodyPanel.Children.Add(new Border
        {
            Background = colors.Background,
            BorderBrush = colors.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid
        });
    }

    private void AddFailureList(IReadOnlyList<AddReferenceFailure> failures)
    {
        var panel = new StackPanel { Margin = new Thickness(2, 0, 0, 4) };
        foreach (var failure in failures.Take(5))
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(failure.Path));
            if (string.IsNullOrWhiteSpace(name))
            {
                name = failure.Path;
            }

            panel.Children.Add(new TextBlock
            {
                Text = $"· {name}：{failure.Reason}",
                FontSize = 11.5,
                Foreground = BodyText,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17,
                Margin = new Thickness(0, 0, 0, 5)
            });
        }

        if (failures.Count > 5)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"还有 {failures.Count - 5} 个项目未列出，请检查桌面和目标位置。",
                FontSize = 11.5,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap
            });
        }

        BodyPanel.Children.Add(panel);
    }

    private void AddEmptyState(string iconKey, string title, string description)
    {
        var copy = new StackPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 12)
        };
        copy.Children.Add(new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = MakeBrush(0xEA, 0xF4, 0xFF),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Child = CreateIconPath(iconKey, BrandColor, 22, 1.7)
        });
        copy.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ink,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            copy.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 11.5,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                LineHeight = 18,
                MaxWidth = 320,
                Margin = new Thickness(0, 5, 0, 0)
            });
        }

        BodyPanel.Children.Add(copy);
    }

    private static ShapePath CreateIconPath(string resourceKey, Color color, double size, double thickness)
    {
        var geometry = (Geometry)System.Windows.Application.Current.FindResource(resourceKey);
        var stroke = new SolidColorBrush(color);
        stroke.Freeze();
        return new ShapePath
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = System.Windows.Media.Brushes.Transparent,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static SolidColorBrush MakeBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private enum ButtonKind
    {
        Primary,
        Secondary,
        Ghost,
        Danger
    }

    private enum NoticeKind
    {
        Info,
        Warn,
        Danger,
        Success
    }

    private readonly record struct StatItem(string Value, string Label, Color Accent);

    private readonly record struct NoticeColors(
        SolidColorBrush Background,
        SolidColorBrush Border,
        SolidColorBrush Accent,
        SolidColorBrush Text);
}
