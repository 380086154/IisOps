namespace IisOps.Core;

public static class LineEdit
{
    public static (string Text, int Caret) DeleteWordBackward(string? text, int caret)
    {
        text ??= "";
        if (caret < 0)
        {
            caret = 0;
        }

        if (caret > text.Length)
        {
            caret = text.Length;
        }

        var index = caret;
        while (index > 0 && char.IsWhiteSpace(text[index - 1]))
        {
            index--;
        }

        while (index > 0 && !char.IsWhiteSpace(text[index - 1]))
        {
            index--;
        }

        return (text.Remove(index, caret - index), index);
    }
}
