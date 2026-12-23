using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LauncherKit.Core.Services;

/// <summary>Windows process inspection used by process discovery and started-process identity capture.</summary>
internal static partial class WindowsProcessNative
{
	internal const uint ProcessQueryLimitedInformation = 0x1000;
	internal const uint Synchronize = 0x00100000;
	private const uint Th32csSnapProcess = 0x00000002;
	private const int ErrorInsufficientBuffer = 122;

	internal static unsafe List<WindowsProcessEntry> GetProcessEntries()
	{
		var rawSnapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
		var entries = new List<WindowsProcessEntry>();
		if (rawSnapshot == 0 || rawSnapshot == -1)
		{
			return entries;
		}

		using var snapshot = new SafeKernelHandle(rawSnapshot);
		var entry = new ProcessEntry32 { Size = (uint)sizeof(ProcessEntry32) };
		if (Process32FirstW(snapshot, ref entry) == 0)
		{
			return entries;
		}

		do
		{
			char* name = entry.ExeFile;
			entries.Add(new WindowsProcessEntry((int)entry.ProcessId, (int)entry.ParentProcessId, new string(name)));
		}
		while (Process32NextW(snapshot, ref entry) != 0);

		return entries;
	}

	internal static SafeKernelHandle? TryOpenProcess(int processId, uint desiredAccess)
	{
		if (processId <= 0)
		{
			return null;
		}

		var rawHandle = OpenProcess(desiredAccess, 0, (uint)processId);
		if (rawHandle == 0)
		{
			return null;
		}

		var handle = new SafeKernelHandle(rawHandle);
		if (handle.IsInvalid)
		{
			handle.Dispose();
			return null;
		}

		return handle;
	}

	internal static WindowsProcessDetails? TryGetDetails(SafeKernelHandle handle)
	{
		if (!TryGetCreationTime(handle, out var creationTimeUtc) || !TryGetImagePath(handle, out var imagePath))
		{
			return null;
		}

		return new WindowsProcessDetails(imagePath, creationTimeUtc);
	}

	internal static bool TryGetCreationTime(int processId, out DateTime creationTimeUtc)
	{
		using var handle = TryOpenProcess(processId, ProcessQueryLimitedInformation);
		if (handle is null)
		{
			creationTimeUtc = default;
			return false;
		}

		return TryGetCreationTime(handle, out creationTimeUtc);
	}

	internal static bool TryGetCreationTime(SafeHandle processHandle, out DateTime creationTimeUtc)
	{
		if (GetProcessTimes(processHandle, out var creationFileTime, out _, out _, out _) != 0)
		{
			try
			{
				creationTimeUtc = DateTime.FromFileTimeUtc(creationFileTime);
				return true;
			}
			catch (ArgumentOutOfRangeException)
			{
				// Not a valid FILETIME; treat the process details as unavailable.
			}
		}

		creationTimeUtc = default;
		return false;
	}

	private static unsafe bool TryGetImagePath(SafeHandle processHandle, out string imagePath)
	{
		const int stackBufferLength = 512;
		var buffer = stackalloc char[stackBufferLength];
		uint length = stackBufferLength;
		if (QueryFullProcessImageNameW(processHandle, 0, buffer, &length) != 0)
		{
			imagePath = new string(buffer, 0, (int)length);
			return true;
		}

		if (Marshal.GetLastWin32Error() == ErrorInsufficientBuffer)
		{
			var largeBuffer = new char[32768];
			fixed (char* large = largeBuffer)
			{
				length = (uint)largeBuffer.Length;
				if (QueryFullProcessImageNameW(processHandle, 0, large, &length) != 0)
				{
					imagePath = new string(large, 0, (int)length);
					return true;
				}
			}
		}

		imagePath = string.Empty;
		return false;
	}

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

	[LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32FirstW")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial int Process32FirstW(SafeKernelHandle snapshot, ref ProcessEntry32 entry);

	[LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "Process32NextW")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial int Process32NextW(SafeKernelHandle snapshot, ref ProcessEntry32 entry);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial nint OpenProcess(uint desiredAccess, int inheritHandle, uint processId);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial int GetProcessTimes(SafeHandle processHandle, out long creationTime, out long exitTime,
		out long kernelTime, out long userTime);

	[LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static unsafe partial int QueryFullProcessImageNameW(SafeHandle processHandle, uint flags, char* exeName, uint* size);

	[StructLayout(LayoutKind.Sequential)]
	private unsafe struct ProcessEntry32
	{
		public uint Size;
		public uint Usage;
		public uint ProcessId;
		public nuint DefaultHeapId;
		public uint ModuleId;
		public uint ThreadCount;
		public uint ParentProcessId;
		public int BasePriority;
		public uint Flags;
		public fixed char ExeFile[260];
	}
}

internal sealed partial class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
	public SafeKernelHandle(nint handle)
		: base(ownsHandle: true)
	{
		SetHandle(handle);
	}

	protected override bool ReleaseHandle() => CloseHandle(handle) != 0;

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial int CloseHandle(nint handle);
}
