using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

namespace FancyADBMirror.App.Controls;

/// <summary>
/// Текущий способ ввода в WPF. Рамки фокуса кнопок, вкладок, сегментов и переключателей
/// показываются только после клавиатурного ввода; после нажатия/прокрутки мышью или касания они скрыты.
/// Поля ввода (TextBox) сохраняют собственную рамку фокуса независимо от способа ввода.
/// </summary>
public sealed class FocusInputMode : DependencyObject
{
    private static readonly Lazy<FocusInputMode> Instance = new(() => new FocusInputMode(), LazyThreadSafetyMode.ExecutionAndPublication);
    // Типы InputReportEventArgs/Raw*InputReport в WPF внутренние; читаем публичные свойства Report и Actions через reflection.
    private static readonly PropertyInfo? ReportProperty =
        typeof(InputManager).Assembly.GetType("System.Windows.Input.InputReportEventArgs")
            ?.GetProperty("Report", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    public static readonly DependencyProperty IsKeyboardProperty = DependencyProperty.Register(
        nameof(IsKeyboard), typeof(bool), typeof(FocusInputMode), new PropertyMetadata(false));

    // Прикреплённое свойство для MultiTrigger в шаблонах: true, когда фокус пришёл с клавиатуры.
    public static readonly DependencyProperty KeyboardModeProperty = DependencyProperty.RegisterAttached(
        "KeyboardMode", typeof(bool), typeof(FocusInputMode), new PropertyMetadata(false));

    public static bool GetKeyboardMode(DependencyObject element) => (bool)element.GetValue(KeyboardModeProperty);
    public static void SetKeyboardMode(DependencyObject element, bool value) => element.SetValue(KeyboardModeProperty, value);

    public static FocusInputMode Current => Instance.Value;

    public bool IsKeyboard
    {
        get => (bool)GetValue(IsKeyboardProperty);
        private set => SetValue(IsKeyboardProperty, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsKeyboardProperty)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsKeyboard)));
    }

    private FocusInputMode()
    {
        // PreProcessInput доставляет сырые отчёты ввода до их преобразования в RoutedEvent.
        InputManager.Current.PreProcessInput += OnPreProcessInput;
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        var input = e.StagingItem?.Input;
        if (input is null) return;

        if (input.GetType().Name == "InputReportEventArgs")
        {
            var report = ReportProperty?.GetValue(input);
            var reportName = report?.GetType().Name;
            var actions = report?.GetType().GetProperty("Actions")?.GetValue(report)?.ToString() ?? string.Empty;

            if (reportName == "RawTextInputReport")
            {
                IsKeyboard = true;
                return;
            }
            if (reportName == "RawKeyboardInputReport")
            {
                // Только настоящее нажатие клавиши: служебный отчёт Activate приходит и при клике мышью.
                if (actions.Contains("KeyDown", StringComparison.Ordinal) || actions.Contains("KeyUp", StringComparison.Ordinal))
                    IsKeyboard = true;
                return;
            }
            if (reportName == "RawMouseInputReport")
            {
                // Только нажатие/колесо: служебные Activate/AbsoluteMove WPF повторяет при смене фокуса.
                if (actions.Contains("Button", StringComparison.Ordinal) || actions.Contains("Wheel", StringComparison.Ordinal))
                    IsKeyboard = false;
                return;
            }
            if (reportName == "RawStylusInputReport")
            {
                if (actions.Contains("InContact", StringComparison.Ordinal) || actions.Contains("Tap", StringComparison.Ordinal))
                    IsKeyboard = false;
            }
            return;
        }

        // Важно: только KeyEventArgs, а не KeyboardEventArgs — события смены фокуса тоже наследуют KeyboardEventArgs.
        if (input is KeyEventArgs or TextCompositionEventArgs)
            IsKeyboard = true;
        else if (input is MouseButtonEventArgs or MouseWheelEventArgs)
            IsKeyboard = false;
    }
}
