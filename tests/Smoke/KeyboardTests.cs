using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Randomizer;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckKeyboard()
    {
        // Route managed WPF events only to this test window. No desktop input is sent.
        void Press(UIElement source, Key key, bool repeat = false)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            if (repeat)
            {
                var setRepeat = typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Тест автоповтора недоступен в этой версии WPF.");
                setRepeat.Invoke(args, [true]);
            }
            source.RaiseEvent(args);
            Pump(25);
        }

        var saved = Frame.Numbers.ToArray();
        var shell = Field<Grid>("Shell");
        var countdown = Field<CheckBox>("UseCountdown");
        if (countdown.IsChecked != true) Click(countdown);
        Pump(300);
        Press(Descendants<TextBox>(Field<NumberField>("FromBox")).Single(), Key.Space);
        Press(countdown, Key.Space);
        Press(Field<Button>("IntroButton"), Key.Space);
        Check(Frame.Phase == ScenePhase.Winner && Frame.Numbers.SequenceEqual(saved),
            "Пробел в поле ввода, на переключателе и на кнопке не запускает розыгрыш.");
        Press(shell, Key.Space);
        Check(Frame.Phase == ScenePhase.Countdown, "Пробел на пульте запускает отсчёт.");
        Pump(300);
        Press(shell, Key.Space, true);
        Check(Frame.Phase == ScenePhase.Countdown, "Автоповтор клавиши не отменяет запуск.");
        Press(shell, Key.Space);
        Check(Frame.Phase == ScenePhase.Winner && Frame.Numbers.SequenceEqual(saved),
            "Отдельное нажатие отменяет отсчёт и возвращает исходный результат.");
        Click("SettingsButton");
        Click("KeysTab");
        var assign = Descendants<Button>(Field<StackPanel>("BindingsPanel")).ElementAt(2);
        Click(assign);
        Press(assign, Key.F7);
        Click("DrawTab");
        Press(shell, Key.F6);
        Check(!Frame.Blackout, "Старая клавиша после переназначения не действует.");
        Press(shell, Key.F7);
        Check(Frame.Blackout, "Переназначенная клавиша включает чёрный экран.");
        Press(shell, Key.F7);
        Click("SettingsButton");
        Click("KeysTab");
        Click(assign);
        Press(assign, Key.F6);
        Click("DrawTab");
        Click(countdown);
    }
}
