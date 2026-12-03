using System;
using System.Buffers.Binary;
using System.IO;

namespace Decompiler
{
    public static class ResourceValidator
    {
        public static void Validate(byte[] bytes)
        {
            if (bytes.Length < 128 || bytes.Length > 128 * 1024 * 1024)
                throw new InvalidDataException("Script resource size is outside supported limits.");

            var magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            var start = magic == 0x37435352 || magic == 0x38435352 ? 16 : 0;

            void Bounds(long at, long size)
            {
                if (at < start || size < 0 || at > bytes.Length || size > bytes.Length - at)
                    throw new InvalidDataException("Script pointer or page is outside the copied resource.");
            }

            uint Field(int at)
            {
                Bounds(start + at, 4);
                return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(start + at, 4));
            }

            int Pointer(long at, long size)
            {
                Bounds(at, 8);
                var value = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)at, 8));
                if ((value & ~0xffffffUL) != 0x50000000UL)
                    throw new InvalidDataException("Unsupported script pointer tag.");
                var offset = start + (int)(value & 0xffffff);
                Bounds(offset, size);
                return offset;
            }

            var code = Field(0x1c);
            var strings = Field(0x70);
            var statics = Field(0x24);
            var natives = Field(0x2c);

            if (code == 0 || code > 128 * 1024 * 1024 || strings > 128 * 1024 * 1024 || natives > 65536 || Field(0x20) > statics)
                throw new InvalidDataException("Script header counts exceed supported limits.");

            void Pages(int field, uint size)
            {
                if (size == 0)
                    return;
                var count = ((long)size + 0x3fff) / 0x4000;
                var table = Pointer(start + field, count * 8);
                for (long i = 0; i < count; i++)
                    Pointer(table + i * 8, Math.Min(0x4000, size - i * 0x4000));
            }

            Pages(0x10, code);
            Pages(0x68, strings);
            if (statics > 0)
                Pointer(start + 0x30, (long)statics * 8);
            if (natives > 0)
                Pointer(start + 0x40, (long)natives * 8);

            var name = Pointer(start + 0x60, 1);
            var terminator = Array.IndexOf(bytes, (byte)0, name, Math.Min(1024, bytes.Length - name));
            if (terminator < 0 || terminator == name)
                throw new InvalidDataException("Script name is missing or unterminated.");
        }
    }
}
