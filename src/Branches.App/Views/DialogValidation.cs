using Avalonia.Controls;

namespace Branches.App.Views;

internal static class DialogValidation
{
    public static async Task AcceptAsync(Func<string?> readText, Func<string, Task<string?>>? validate, Button button,
        TextBlock errorText, Action<string> accept, Control? focusOnError = null)
    {
        var value = readText()?.Trim() ?? "";
        if (value.Length == 0) return;

        button.IsEnabled = false;
        try
        {
            var error = validate is null ? null : await validate(value);
            if (!button.IsEffectivelyVisible || readText()?.Trim() != value) return;
            if (error is not null)
            {
                errorText.Text = error;
                errorText.IsVisible = true;
                focusOnError?.Focus();
                return;
            }
            accept(value);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }
}
