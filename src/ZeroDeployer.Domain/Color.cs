namespace ZeroDeployer.Domain;

public enum Color
{
    Blue = 1,
    Green = 2,
}

public static class Colores
{
    public static Color Otro(this Color color) => color == Color.Blue ? Color.Green : Color.Blue;
}
