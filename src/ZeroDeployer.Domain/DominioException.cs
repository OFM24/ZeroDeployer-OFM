namespace ZeroDeployer.Domain;

/// <summary>Un dato incumple una regla del dominio.</summary>
public class DominioException(string mensaje) : Exception(mensaje);
