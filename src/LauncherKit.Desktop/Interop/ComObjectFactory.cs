using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace LauncherKit.Desktop.Interop;

/// <summary>Creates COM objects through <c>CoCreateInstance</c> and wraps them with <see cref="StrategyBasedComWrappers"/>.</summary>
internal sealed partial class ComObjectFactory : IComObjectFactory
{
	private const uint ClsctxInprocServer = 0x1;

	private readonly StrategyBasedComWrappers _comWrappers = new();

	public T CreateInstance<T>(Guid clsid, Guid iid)
		where T : class
	{
		Marshal.ThrowExceptionForHR(CoCreateInstance(clsid, 0, ClsctxInprocServer, iid, out var instance));
		return GetObjectForComInstance<T>(instance);
	}

	public T GetObjectForComInstance<T>(nint instance)
		where T : class
	{
		object wrapper;
		try
		{
			wrapper = _comWrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);
		}
		finally
		{
			Marshal.Release(instance);
		}

		if (wrapper is T result)
			return result;

		Release(wrapper);
		throw new InvalidCastException($"The COM object does not implement {typeof(T).Name}.");
	}

	public void Release(object comObject)
	{
		if (comObject is ComObject wrapper)
			wrapper.FinalRelease();
	}

	[LibraryImport("ole32.dll")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial int CoCreateInstance(
		in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);
}
