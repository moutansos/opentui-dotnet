using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class NestedOpacityDemo : IDemo
{
    public string Title => "Overlapping and nested opacity";
    public string Description => "Four independently fading panels and multiplied parent/child opacity. Keys: 1-4 toggle, A animate, Esc back.";

    private static readonly Color[] Hues =
    [
        Color.Rgb(233, 69, 96),
        Color.Rgb(30, 120, 220),
        Color.Rgb(150, 80, 210),
        Color.Rgb(22, 160, 133),
    ];

    private static readonly Color White = Color.Rgb(255, 255, 255);

    public void Run(DemoHost host)
    {
        float[] opacities = [1.0f, 0.8f, 0.5f, 0.3f];
        bool animating = false;
        double phase = 0;
        int frame = 0;

        while (true)
        {
            if (!host.NextFrame(TimeSpan.FromMilliseconds(50)))
            {
                if (!host.IsInteractive || host.LastKey is not { } key || key.Key == "escape") return;
                if (key.Key.Length == 1) HandleKey(key.Key[0]);
            }

            // Keep the first frame pristine; exercise all toggles, then animation in --check.
            if (!host.IsInteractive)
            {
                if (frame == 1)
                    foreach (char key in "1234")
                        HandleKey(key);

                if (frame == 2)
                    HandleKey('a');
            }

            if (animating)
            {
                phase += 0.05;
                for (int i = 0; i < opacities.Length; i++)
                    opacities[i] = (float)(0.3 + 0.7 * Math.Abs(Math.Sin(phase + i * 0.5)));
            }

            frame++;

            // Recheck on every frame so shrinking and enlarging the terminal is supported.
            if (!host.RequireSize(76, 20)) continue;
            host.Render(buffer => Draw(buffer, host, opacities, animating));
        }

        void HandleKey(char key)
        {
            if (key is >= '1' and <= '4')
            {
                int index = key - '1';
                opacities[index] = opacities[index] == 1.0f ? 0.3f : 1.0f;
            }
            else if (key is 'a' or 'A')
            {
                animating = !animating;
                phase = 0;
            }
        }
    }

    private void Draw(OptimizedBuffer buffer, DemoHost host, float[] opacities, bool animating)
    {
        Ui.Chrome(buffer, host, Title, "1-4 toggle opacity · A animate/stop · Esc menu");
        buffer.DrawText($"Animation: {(animating ? "on" : "off")}", 1, 2, Palette.Muted);

        // A patterned, opaque backdrop makes blending and paint order visible.
        for (int row = 3; row < 17; row++)
            buffer.DrawText(new string(row % 2 == 0 ? '·' : '-', host.Width - 2), 1, row, Palette.Muted);

        for (int i = 0; i < opacities.Length; i++)
        {
            int x = 1 + i * 7, y = 3 + i * 2;
            buffer.PushOpacity(opacities[i]);
            try
            {
                buffer.DrawBox(x, y, 20, 7, White, Hues[i], title: $" Panel {i + 1} ");
                buffer.DrawText($"Opacity: {opacities[i]:0.00}", x + 2, y + 1, White, Hues[i]);
            }
            finally { buffer.PopOpacity(); }
        }

        buffer.PushOpacity(0.7f);
        try
        {
            buffer.DrawBox(45, 3, 30, 10, White, Hues[0], title: " Parent: 0.7 ");
            buffer.PushOpacity(0.5f);
            try
            {
                buffer.DrawBox(47, 6, 26, 5, White, Hues[1], title: " Child: 0.5 ");
                buffer.DrawText("0.7 x 0.5 = 0.35", 49, 8, White, Hues[1], TextAttributes.Bold);
            }
            finally { buffer.PopOpacity(); }
        }
        finally { buffer.PopOpacity(); }

        // No opacity push here: this must render at full strength after both pops.
        buffer.FillRect(45, 14, 30, 3, Hues[1]);
        buffer.DrawText("Opaque reference: 1.00", 47, 15, White, Hues[1], TextAttributes.Bold);
    }
}
