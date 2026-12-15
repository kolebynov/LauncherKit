using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LauncherKit.Infrastructure;

namespace LauncherKit.LogsCollector.Core;

/// <summary>Reads system facts through BCL and Win32 APIs only (no WMI), so it works under NativeAOT.</summary>
public sealed unsafe partial class WindowsSystemInfoProbe(IRegistryManager registryManager) : ISystemInfoProbe
{
	private const string ProcessorKey = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0";
	private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
	private const uint DxgiAdapterFlagSoftware = 2;
	private const ushort AllProcessorGroups = 0xFFFF;
	private const int ErrorNotReady = 21;
	private const int ErrorNoMediaInDrive = 1112;
	private const uint SemFailCriticalErrors = 1;

	// IDXGIFactory1::EnumAdapters1 and IDXGIAdapter1::GetDesc1 vtable slots (after IUnknown, IDXGIObject and the base interface).
	private const int EnumAdapters1Slot = 12;
	private const int GetDesc1Slot = 10;
	private const int ReleaseSlot = 2;

	private static readonly Guid DxgiFactory1Iid = new("770aae78-f26f-4dba-a829-253c83d1b387");

	public OperatingSystemInfo GetOperatingSystem() =>
		new(RuntimeInformation.OSDescription, RuntimeInformation.OSArchitecture);

	public CpuInfo GetCpu()
	{
		if (registryManager.GetValue(ProcessorKey, "ProcessorNameString") is not string { Length: > 0 } model)
			throw new InvalidOperationException("Processor name is missing in the registry.");

		// Environment.ProcessorCount is limited by the process affinity and CPU limits; this counts every active processor.
		var count = GetActiveProcessorCount(AllProcessorGroups);
		return count != 0
			? new CpuInfo(model.Trim(), (int)count)
			: throw new Win32Exception(Marshal.GetLastPInvokeError());
	}

	public IReadOnlyList<GpuInfo> GetGpus()
	{
		Marshal.ThrowExceptionForHR(CreateDXGIFactory1(DxgiFactory1Iid, out var factory));
		try
		{
			var gpus = new List<GpuInfo>();
			var enumAdapters = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)GetMethod(factory, EnumAdapters1Slot);
			for (uint i = 0; ; i++)
			{
				nint adapter;
				var hr = enumAdapters(factory, i, &adapter);
				if (hr == DxgiErrorNotFound)
					return gpus;

				Marshal.ThrowExceptionForHR(hr);
				try
				{
					DxgiAdapterDesc1 desc;
					Marshal.ThrowExceptionForHR(
						((delegate* unmanaged[Stdcall]<nint, DxgiAdapterDesc1*, int>)GetMethod(adapter, GetDesc1Slot))(adapter, &desc));
					gpus.Add(new GpuInfo(new string((char*)desc.Description).Trim(), desc.DedicatedVideoMemory,
						(desc.Flags & DxgiAdapterFlagSoftware) != 0));
				}
				finally
				{
					Release(adapter);
				}
			}
		}
		finally
		{
			Release(factory);
		}
	}

	public MemoryInfo GetMemory()
	{
		var info = new PerformanceInformation { Cb = (uint)sizeof(PerformanceInformation) };
		if (!GetPerformanceInfo(&info, info.Cb))
			throw new Win32Exception(Marshal.GetLastPInvokeError());

		ulong pageSize = info.PageSize;
		return new MemoryInfo(info.PhysicalTotal * pageSize, info.PhysicalAvailable * pageSize,
			info.CommitTotal * pageSize, info.CommitLimit * pageSize);
	}

	public IReadOnlyList<PageFileInfo> GetPageFiles()
	{
		var pageFiles = new List<PageFileInfo>();
		var handle = GCHandle.Alloc(pageFiles);
		try
		{
			if (!EnumPageFiles(&OnPageFile, GCHandle.ToIntPtr(handle)))
				throw new Win32Exception(Marshal.GetLastPInvokeError());
		}
		finally
		{
			handle.Free();
		}

		// The callback reports sizes in pages.
		var pageSize = (ulong)Environment.SystemPageSize;
		return pageFiles.ConvertAll(x => x with { Size = x.Size * pageSize, InUse = x.InUse * pageSize, Peak = x.Peak * pageSize });
	}

	public IReadOnlyList<string> GetDriveNames() =>
		DriveInfo.GetDrives().Where(x => x.DriveType is DriveType.Fixed or DriveType.Removable).Select(x => x.Name).ToList();

	public DriveSpaceInfo? GetDriveSpace(string driveName)
	{
		// Without SEM_FAILCRITICALERRORS Windows may show a "no disk" dialog for an empty removable drive.
		uint previousMode;
		if (!SetThreadErrorMode(SemFailCriticalErrors, &previousMode))
			throw new Win32Exception(Marshal.GetLastPInvokeError());

		ulong available, total;
		bool succeeded;
		int error;
		try
		{
			succeeded = GetDiskFreeSpaceEx(driveName, &available, &total, null);
			error = Marshal.GetLastPInvokeError();
		}
		finally
		{
			SetThreadErrorMode(previousMode, null);
		}

		if (succeeded)
			return new DriveSpaceInfo(total, available);

		return error is ErrorNotReady or ErrorNoMediaInDrive ? null : throw new Win32Exception(error);
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
	private static int OnPageFile(nint context, EnumPageFileInformation* information, char* fileName)
	{
		var pageFiles = (List<PageFileInfo>)GCHandle.FromIntPtr(context).Target!;
		pageFiles.Add(new PageFileInfo(GetVolume(new string(fileName)), information->TotalSize, information->TotalInUse,
			information->PeakUsage));
		return 1;
	}

	// Only the volume (e.g. "C:") is reported: a custom paging file path may contain private directory names.
	private static string GetVolume(string path)
	{
		var colon = path.IndexOf(':', StringComparison.Ordinal);
		return colon > 0 ? path.Substring(colon - 1, 2) : "Unknown volume";
	}

	private static void* GetMethod(nint comObject, int slot) => (*(void***)comObject)[slot];

	private static void Release(nint comObject) =>
		((delegate* unmanaged[Stdcall]<nint, uint>)GetMethod(comObject, ReleaseSlot))(comObject);

	[LibraryImport("dxgi.dll")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial int CreateDXGIFactory1(in Guid riid, out nint factory);

	[LibraryImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool GetPerformanceInfo(PerformanceInformation* information, uint size);

	[LibraryImport("kernel32.dll", EntryPoint = "K32EnumPageFilesW", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool EnumPageFiles(
		delegate* unmanaged[Stdcall]<nint, EnumPageFileInformation*, char*, int> callback, nint context);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial uint GetActiveProcessorCount(ushort groupNumber);

	[LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool GetDiskFreeSpaceEx(string directoryName, ulong* freeBytesAvailableToCaller, ulong* totalNumberOfBytes,
		ulong* totalNumberOfFreeBytes);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetThreadErrorMode(uint newMode, uint* oldMode);

	private struct PerformanceInformation
	{
		public uint Cb;
		public nuint CommitTotal;
		public nuint CommitLimit;
		public nuint CommitPeak;
		public nuint PhysicalTotal;
		public nuint PhysicalAvailable;
		public nuint SystemCache;
		public nuint KernelTotal;
		public nuint KernelPaged;
		public nuint KernelNonpaged;
		public nuint PageSize;
		public uint HandleCount;
		public uint ProcessCount;
		public uint ThreadCount;
	}

	// Positional fields keep the native layout without CS0649 for fields only native code writes.
	private readonly record struct EnumPageFileInformation(uint Cb, uint Reserved, nuint TotalSize, nuint TotalInUse, nuint PeakUsage);

	private struct DxgiAdapterDesc1
	{
		public fixed char Description[128];
		public uint VendorId;
		public uint DeviceId;
		public uint SubSysId;
		public uint Revision;
		public nuint DedicatedVideoMemory;
		public nuint DedicatedSystemMemory;
		public nuint SharedSystemMemory;
		public uint AdapterLuidLowPart;
		public int AdapterLuidHighPart;
		public uint Flags;
	}
}
