using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Controls;

/// <summary>数字の見出し: 1 文の中の数字だけを大きく描く（文は変えない。読み上げは 1 文のまま）。</summary>
public static class BigNumberText
{
    public static void Set(TextBlock target, string sentence, Brush text, Brush number)
    {
        target.Inlines.Clear();
        foreach (Match m in Regex.Matches(sentence, "[0-9]+|[^0-9]+"))
        {
            var isNumber = char.IsAsciiDigit(m.Value[0]);
            var run = new Run { Text = m.Value, Foreground = isNumber ? number : text };
            if (isNumber)
            {
                run.FontSize = 40;
                run.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                Typography.SetNumeralAlignment(run, FontNumeralAlignment.Tabular);
            }
            target.Inlines.Add(run);
        }
        AutomationProperties.SetName(target, sentence);
    }
}
