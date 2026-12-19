using Zafiro.DivineBytes;

namespace DotnetPackaging;

public static class LinuxElfInspector
{
    private const int EtExec = 2;
    private const int EtDyn = 3;
    private const int HeaderLength = 20; // Mayor longitud necesaria para verificar ELF32 y ELF64
    private const int ExecutableCheckLength = 18;

    public static Task<Result<Architecture>> GetArchitecture(this IByteSource file)
    {
        return file.Take(HeaderLength).ReadAll().Bind(ParseElfHeader);
    }

    private static Result<Architecture> ParseElfHeader(byte[] bytes)
    {
        if (bytes.Length < 20)
        {
            return Result.Failure<Architecture>("Incomplete ELF header");
        }

        // Comprobamos el número mágico
        if (bytes[0] != 0x7F || bytes[1] != 'E' || bytes[2] != 'L' || bytes[3] != 'F')
        {
            return Result.Failure<Architecture>("Not an ELF file");
        }

        var fileClass = bytes[4]; // 1 = ELF32, 2 = ELF64
        var dataEncoding = bytes[5]; // 0 = inválido, 1 = Little Endian, 2 = Big Endian

        // In both ELF32 and ELF64, e_machine follows the 16-byte identification and 2-byte e_type.
        var architecture = BitConverter.ToUInt16(bytes, 18);
        if (dataEncoding == 2) // Si es Big Endian, invertimos los bytes
        {
            architecture = (ushort)((architecture >> 8) | (architecture << 8));
        }

        // Caso especial para archivos ELF .NET linux-x64
        if (fileClass == 2 && architecture == 1)
        {
            return Architecture.X64; // x86_64 asumido
        }

        return architecture switch
        {
            0x03 => Architecture.X86,
            0x3E => Architecture.X64,
            0x28 => Architecture.Arm32,
            0xB7 => Architecture.Arm64,
            _ => Result.Failure<Architecture>("Unknown architecture")
        };
    }

    public static Task<Result<bool>> IsElf(this IByteSource file)
    {
        return file.Take(ExecutableCheckLength).ReadAll().Bind(CheckElfExecutable);
    }

    private static Result<bool> CheckElfExecutable(byte[] bytes)
    {
        if (bytes.Length < ExecutableCheckLength)
        {
            return Result.Failure<bool>("Not enough bytes to check ELF header");
        }

        var magicBytes = new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' };
        if (!magicBytes.SequenceEqual(bytes[0..4]))
        {
            return false;
        }

        var eType = BitConverter.ToInt16(bytes, 16);
        var isExecutable = eType == EtExec || eType == EtDyn;
        return Result.Success(isExecutable);
    }
}