using System;
using System.Buffers.Binary;

namespace Decompiler
{
	internal static class Utils
	{
		public static uint Joaat(string str)
		{
			uint hash = 0;
			foreach (var ch in str)
			{
				hash += char.ToLowerInvariant(ch);
				hash += hash << 10;
				hash ^= hash >> 6;
			}

			hash += hash << 3;
			hash ^= hash >> 11;
			hash += hash << 15;
			return hash;
		}

		public static string Represent(long value, Types.TypeInfo type)
		{
			if (type == Types.FLOAT)
				return BitConverter.Int32BitsToSingle((int)value).ToString() + "f";

			if (type.Enum != null)
				if (type.Enum.TryGetValue((int)value, out var enumValue))
					return enumValue;

			return value is > int.MaxValue and <= uint.MaxValue ? ((int)(uint)value).ToString() : value.ToString();
		}

		public static ushort SwapEndian(ushort num) => BinaryPrimitives.ReverseEndianness(num);
	}
}
