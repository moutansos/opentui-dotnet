using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class BouncingBallDemo : IDemo
{
    public string Title => "Bouncing balls";
    public string Description => "Half-block glyphs give two vertical pixels per cell. Keys: g gravity, +/- balls, r reset.";

    private const float Gravity = 0.32f, Damping = 0.88f, Kick = 3.4f;

    private static readonly Color[] Hues =
    [
        Color.Rgb(120, 200, 255),
        Color.Rgb(255, 140, 170),
        Color.Rgb(150, 235, 160),
        Color.Rgb(255, 200, 110),
        Color.Rgb(200, 160, 255),
        Color.Rgb(120, 230, 225),
    ];

    /// <summary>X is in cells, Y in half cells, so one step down is half the height of one right.</summary>
    private sealed class Ball
    {
        public float X, Y, VelocityX, VelocityY;
        public Color Color;
        public int Bounces;
        public readonly Queue<(int X, int Y)> Trail = new();
    }

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(40, 12))
        {
            Ui.WaitForExit(host);
            return;
        }

        Random random = new(7); // Seeded: headless frames stay reproducible.
        List<Ball> balls = new();
        const int defaultCount = 3;
        int wanted = defaultCount;
        bool gravity = false;
        int frame = 0;

        while (true)
        {
            int panelWidth = Math.Max(12, host.Width - 2), panelHeight = Math.Max(6, host.Height - 5);
            int fieldWidth = panelWidth - 2, fieldHeight = (panelHeight - 2) * 2;

            while (balls.Count < wanted)
                balls.Add(Spawn(random, balls.Count, fieldWidth, fieldHeight));

            while (balls.Count > wanted)
                balls.RemoveAt(balls.Count - 1);

            foreach (Ball ball in balls)
                Step(ball, fieldWidth, fieldHeight, gravity);

            frame++;

            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "g gravity · +/- balls · r reset · any other key returns");
                buffer.DrawBox(1, 2, panelWidth, panelHeight, Palette.Border, Palette.Panel, title: " field ");

                // Merge every half-cell into its containing cell before drawing.
                Dictionary<(int X, int Y), (int Mask, Color Color)> cells = new();
                foreach (Ball ball in balls)
                {
                    int age = 0;
                    foreach ((int X, int Y) point in ball.Trail)
                        Plot(cells, point.X, point.Y, Dim(ball.Color, 0.25f + 0.5f * age++ / Math.Max(1, ball.Trail.Count)));
                    Plot(cells, (int)MathF.Round(ball.X), (int)MathF.Round(ball.Y), ball.Color);
                }

                foreach (((int x, int y), (int mask, Color color)) in cells)
                {
                    if (x < 0 || y < 0 || x >= fieldWidth || y >= fieldHeight / 2) continue;
                    buffer.DrawText(mask == 3 ? "█" : mask == 1 ? "▀" : "▄", 2 + x, 3 + y, color, Palette.Panel);
                }

                string status = $"balls {balls.Count} · gravity {(gravity ? "on" : "off")} · bounces {balls.Sum(ball => ball.Bounces)} · frame {frame}";
                buffer.DrawText(Ui.Fit(status, host.Width - 2), 1, 2 + panelHeight, Palette.Muted);
            });

            if (host.NextFrame(TimeSpan.FromMilliseconds(45))) continue;
            ConsoleKeyInfo? key = host.LastKey;
            if (key is null) return; // headless budget spent

            switch (key.Value.KeyChar)
            {
                case 'g' or 'G':
                    gravity = !gravity;
                    break;
                case 'r' or 'R':
                    balls.Clear();
                    wanted = defaultCount;
                    break;
                case '+' or '=':
                    wanted = Math.Min(wanted + 1, Hues.Length * 2);
                    break;
                case '-' or '_':
                    wanted = Math.Max(wanted - 1, 1);
                    break;
                default:
                    return;
            }
        }
    }

    private static Ball Spawn(Random random, int index, int fieldWidth, int fieldHeight) => new()
    {
        X = fieldWidth * (0.2f + 0.6f * (float)random.NextDouble()),
        Y = fieldHeight * (0.2f + 0.4f * (float)random.NextDouble()),
        VelocityX = (random.Next(2) == 0 ? -1 : 1) * (0.45f + 0.5f * (float)random.NextDouble()),
        VelocityY = (random.Next(2) == 0 ? -1 : 1) * (0.9f + 1.0f * (float)random.NextDouble()),
        Color = Hues[index % Hues.Length],
    };

    private static void Step(Ball ball, int fieldWidth, int fieldHeight, bool gravity)
    {
        if (gravity)
            ball.VelocityY += Gravity;

        ball.X += ball.VelocityX;
        ball.Y += ball.VelocityY;

        float maxX = fieldWidth - 1, maxY = fieldHeight - 1;
        if (ball.X < 0 || ball.X > maxX)
        {
            ball.X = Math.Clamp(ball.X < 0 ? -ball.X : 2 * maxX - ball.X, 0, maxX);
            ball.VelocityX = -ball.VelocityX;
            ball.Bounces++;
        }

        if (ball.Y < 0 || ball.Y > maxY)
        {
            bool floor = ball.Y > maxY;
            ball.Y = Math.Clamp(floor ? 2 * maxY - ball.Y : -ball.Y, 0, maxY);
            ball.VelocityY = -ball.VelocityY * (gravity ? Damping : 1f);
            ball.Bounces++;
            // Under gravity a damped ball settles; re-kick it so the demo keeps moving.
            if (gravity && floor && MathF.Abs(ball.VelocityY) < 1.2f)
                ball.VelocityY = -Kick;
        }

        ball.Trail.Enqueue(((int)MathF.Round(ball.X), (int)MathF.Round(ball.Y)));

        while (ball.Trail.Count > 9)
            ball.Trail.Dequeue();
    }

    private static void Plot(Dictionary<(int X, int Y), (int Mask, Color Color)> cells, int x, int halfY, Color color)
    {
        (int X, int Y) key = (x, halfY / 2);
        int bit = halfY % 2 == 0 ? 1 : 2; // 1 = upper half block, 2 = lower half block

        cells[key] = cells.TryGetValue(key, out (int Mask, Color Color) existing)
            ? (existing.Mask | bit, color)
            : (bit, color);
    }

    private static Color Dim(Color color, float factor) =>
        Color.Rgb((byte)(color.Red * factor), (byte)(color.Green * factor), (byte)(color.Blue * factor));
}
