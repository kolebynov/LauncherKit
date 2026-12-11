namespace LauncherKit.Desktop.Interop;

/// <summary>Creates, wraps and releases COM objects of <c>[GeneratedComInterface]</c> interfaces.</summary>
internal interface IComObjectFactory
{
	/// <summary>
	/// Creates an in-process instance of the COM class <paramref name="clsid"/> and returns its managed wrapper for the
	/// interface <typeparamref name="T"/>, whose IID is <paramref name="iid"/>.
	/// </summary>
	T CreateInstance<T>(Guid clsid, Guid iid)
		where T : class;

	/// <summary>
	/// Returns the managed wrapper for the interface <typeparamref name="T"/> of a COM interface pointer the caller
	/// owns, taking over the caller's reference.
	/// </summary>
	T GetObjectForComInstance<T>(nint instance)
		where T : class;

	/// <summary>Releases the COM object of a wrapper returned by this factory now rather than at finalization.</summary>
	void Release(object comObject);
}
