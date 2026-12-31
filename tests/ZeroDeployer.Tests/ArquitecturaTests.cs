using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using ZeroDeployer.Api;
using ZeroDeployer.Application;

namespace ZeroDeployer.Tests;

/// <summary>
/// Lo que entra (endpoints, webhook, servicios de fondo) solo habla con los casos de uso. De los puertos de salida solo saben
/// quienes los implementan y las excepciones de abajo.
/// </summary>
public class ArquitecturaTests
{
    private const BindingFlags Todo =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<Type, string> Excepciones = new()
    {
        [typeof(Composicion)] = "Une cada puerto con su adaptador: es lo único que hace.",
    };

    private static readonly HashSet<Type> Puertos = typeof(Desplegar).Assembly.GetExportedTypes().Where(t => t.IsInterface).ToHashSet();

    [Fact]
    public void Lo_que_entra_no_usa_los_puertos_de_salida()
    {
        Assert.Contains(typeof(IRegistro), Puertos);
        var entradas = typeof(Trabajador)
            .Assembly.GetTypes()
            .Where(t => !Implementa(Raiz(t)) && !Excepciones.ContainsKey(Raiz(t)))
            .ToList();
        Assert.Contains(typeof(Endpoints), entradas);
        Assert.Contains(typeof(Trabajador), entradas);
        Assert.Empty(entradas.SelectMany(t => PuertosQueUsa(t).Select(p => $"{t.FullName} usa {p.Name}")));
    }

    [Fact]
    public void Las_excepciones_siguen_haciendo_falta() =>
        Assert.All(Excepciones.Keys, t => Assert.NotEmpty(Anidados(t).SelectMany(PuertosQueUsa)));

    [Fact]
    public void El_test_ve_un_puerto_se_pida_como_se_pida() =>
        Assert.All(typeof(Infractores).GetNestedTypes(BindingFlags.NonPublic), t =>
            Assert.Contains(typeof(IRegistro), Anidados(t).SelectMany(PuertosQueUsa))
        );

    private static bool Implementa(Type tipo) => tipo.GetInterfaces().Any(Puertos.Contains);

    // El compilador saca las lambdas y los métodos asíncronos a tipos anidados: cuentan como parte del suyo.
    private static Type Raiz(Type tipo) => tipo.DeclaringType is { } padre ? Raiz(padre) : tipo;

    private static IEnumerable<Type> Anidados(Type tipo) => tipo.GetNestedTypes(Todo).SelectMany(Anidados).Append(tipo);

    private static IEnumerable<Type> PuertosQueUsa(Type tipo)
    {
        var metodos = tipo.GetMethods(Todo).Cast<MethodBase>().Concat(tipo.GetConstructors(Todo)).ToList();
        return tipo.GetFields(Todo)
            .Select(f => f.FieldType)
            .Concat(metodos.SelectMany(m => m.GetParameters()).Select(p => p.ParameterType))
            .Concat(metodos.OfType<MethodInfo>().Select(m => m.ReturnType))
            .Concat(metodos.SelectMany(Llamadas).SelectMany(m => m.GetGenericArguments().Append(m.DeclaringType!)))
            .SelectMany(ConSusArgumentos)
            .Where(EsPuertoOAdaptador)
            .Distinct();
    }

    // Pedir el adaptador concreto es lo mismo que pedir su puerto.
    private static bool EsPuertoOAdaptador(Type tipo) =>
        Puertos.Contains(tipo) || (tipo.Assembly == typeof(Trabajador).Assembly && Implementa(tipo));

    private static IEnumerable<Type> ConSusArgumentos(Type tipo) => tipo.GetGenericArguments().SelectMany(ConSusArgumentos).Append(tipo);

    /// <summary>Los métodos genéricos o de un puerto que llama, para ver también GetRequiredService&lt;IPuerto&gt;().</summary>
    private static IEnumerable<MethodInfo> Llamadas(MethodBase metodo)
    {
        const byte call = 0x28;
        const byte callvirt = 0x6F;
        var codigo = metodo.GetMethodBody()?.GetILAsByteArray() ?? [];
        for (var i = 0; i + 4 < codigo.Length; i++)
        {
            // Sin descodificar cada instrucción: un byte de datos puede parecer una llamada, pero entonces no suele resolver a nada.
            if (codigo[i] is call or callvirt && Resolver(metodo, BitConverter.ToInt32(codigo, i + 1)) is { } llamado)
                yield return llamado;
        }
    }

    private static MethodInfo? Resolver(MethodBase desde, int referencia)
    {
        var delTipo = desde.DeclaringType!.IsGenericType ? desde.DeclaringType.GetGenericArguments() : null;
        var delMetodo = desde.IsGenericMethod ? desde.GetGenericArguments() : null;
        try
        {
            return desde.Module.ResolveMethod(referencia, delTipo, delMetodo) as MethodInfo;
        }
        catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Todas las formas de saltarse la regla que el test tiene que ver.</summary>
    private static class Infractores
    {
        private sealed class PorConstructor(IRegistro registro)
        {
            public string Leer() => registro.LeerLog("");
        }

        private static class PorParametro
        {
            public static void Pedir(IRegistro registro) => registro.Anotar("", "");
        }

        private static class PorLambda
        {
            public static Delegate Endpoint() => (string id, IRegistro registro) => registro.LeerLog(id);
        }

        private static class PorServicio
        {
            public static object Pedir(IServiceProvider servicios) => servicios.GetRequiredService<IRegistro>();
        }
    }
}
