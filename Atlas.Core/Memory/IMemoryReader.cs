using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Atlas.Core.Memory;

/// <summary>Main-module description for the attached process.</summary>
public sealed record ModuleInfo(string Name, long BaseAddress, int Size);

/// <summary>Exact-length read-only memory access (fail-closed).</summary>
public interface IMemoryReader
{
    byte[] ReadBytes(long address, int length);
    long ReadPointer(long address) => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(address, 8));
    int ReadInt32(long address) => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(address, 4));
}

/// <summary>
/// Read-only access to a live Windows process via OpenProcess +
/// ReadProcessMemory. No write access is ever requested.
/// </summary>
public sealed class ProcessMemoryReader : IMemoryReader, IDisposable
{
    private readonly SafeProcessHandle _handle;

    private ProcessMemoryReader(int processId, SafeProcessHandle handle, ModuleInfo mainModule)
    {
        ProcessId = processId;
        _handle = handle;
        MainModule = mainModule;
    }

    public int ProcessId { get; }
    public ModuleInfo MainModule { get; }

    public static ProcessMemoryReader Attach(int processId)
    {
        SafeProcessHandle handle = OpenProcess(ProcessVmRead | ProcessQueryInformation, false, processId);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new InvalidOperationException(
                $"OpenProcess failed for PID {processId} (error {error}).");
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            ProcessModule? main = process.MainModule
                ?? throw new InvalidOperationException($"Process {processId} has no main module.");
            var info = new ModuleInfo(
                main.ModuleName,
                main.BaseAddress.ToInt64(),
                main.ModuleMemorySize);
            return new ProcessMemoryReader(processId, handle, info);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static ProcessMemoryReader AttachByName(string processName)
    {
        Process[] matches = Process.GetProcessesByName(processName);
        if (matches.Length == 0)
            throw new InvalidOperationException($"No running process named '{processName}' found.");
        using Process process = matches[0];
        return Attach(process.Id);
    }

    /// <summary>Reads the entire main-module image (unreadable chunks zero-filled).</summary>
    public byte[] ReadModuleImage()
    {
        var image = new byte[MainModule.Size];
        var buffer = new byte[4 * 1024 * 1024];
        for (int offset = 0; offset < image.Length; offset += buffer.Length)
        {
            int want = Math.Min(buffer.Length, image.Length - offset);
            try
            {
                byte[] chunk = ReadBytes(MainModule.BaseAddress + offset, want);
                chunk.CopyTo(image, offset);
            }
            catch (InvalidDataException)
            {
                // Leave zeros: pattern scan simply won't match there.
            }
        }
        return image;
    }

    public byte[] ReadBytes(long address, int length)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        byte[] buffer = new byte[length];
        bool ok = ReadProcessMemory(_handle, (nint)address, buffer, length, out nint bytesRead);
        if (!ok || bytesRead != length)
        {
            throw new InvalidDataException(
                $"ReadProcessMemory failed at 0x{address:X} ({length} bytes, read {bytesRead}, error {Marshal.GetLastWin32Error()}).");
        }
        return buffer;
    }

    public void Dispose() => _handle.Dispose();

    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryInformation = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(
        SafeProcessHandle handle, nint baseAddress, byte[] buffer, int size, out nint bytesRead);
}

/// <summary>In-memory reader over a byte[] image (tests / synthetic layouts).</summary>
public sealed class SyntheticMemoryReader : IMemoryReader
{
    private readonly byte[] _image;

    public SyntheticMemoryReader(byte[] image, long baseAddress)
    {
        _image = image ?? throw new ArgumentNullException(nameof(image));
        BaseAddress = baseAddress;
    }

    public long BaseAddress { get; }

    public byte[] ReadBytes(long address, int length)
    {
        long offset = address - BaseAddress;
        if (offset < 0 || offset + length > _image.Length)
            throw new InvalidDataException(
                $"Synthetic read out of range: 0x{address:X} ({length} bytes, image { _image.Length} at 0x{BaseAddress:X}).");
        byte[] result = new byte[length];
        Array.Copy(_image, offset, result, 0, length);
        return result;
    }
}

// File-scope helpers over SyntheticMemoryReader images are in tests.
