using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenLock;

public static class Synth
{
	/// <summary>One sound; <paramref name="Samples"/> gives it at full scale (-1 to 1).</summary>
	public sealed record Voice(string Id, string Name, string Description, Func<double[]> Samples)
	{
		public short[] Render(double level = 1.0)
		{
			return Samples().Select((double v) => (short)Math.Round(v * level * 32767.0)).ToArray();
		}
	}

	/// <summary>How loud a sound is written into the mod, as a share of full scale. The page plays previews at the same level (LEVELS in app.js).</summary>
	public static double Level(string volume)
	{
		return volume switch
		{
			"quiet" => 0.25,
			"loud" => 1.0,
			_ => 0.5,
		};
	}

	public const int Rate = 44100;

	public static readonly Voice[] All = new Voice[13]
	{
		new Voice("clink", "Clink", "Bright tap on a ceramic cup", () => Make(0.35, (double t) => Partial(t, 2637.0, 28.0) + 0.6 * Partial(t, 3951.0, 40.0) + 0.35 * Partial(t, 5274.0, 60.0))),
		new Voice("glass", "Glass", "Short shatter with a sparkly tail", () => Make(0.45, (double t) => 0.55 * Noise(t) * Math.Exp((0.0 - t) * 25.0) * HighPass(t) + Sparkle(t))),
		new Voice("tick", "Tick", "Dry, tiny click", () => Make(0.08, (double t) => ((t < 0.0015) ? 1.0 : 0.0) + Partial(t, 6000.0, 120.0))),
		new Voice("pop", "Pop", "Bubble pop", () => Make(0.12, (double t) => Math.Sin(Math.PI * 2.0 * Sweep(t, 900.0, 280.0, 0.06)) * Math.Exp((0.0 - t) * 30.0))),
		new Voice("bell", "Bell", "Small metal bell", () => Make(0.9, (double t) => Math.Sin(Math.PI * 1760.0 * t + 2.5 * Math.Exp((0.0 - t) * 6.0) * Math.Sin(Math.PI * 2464.0 * t)) * Math.Exp((0.0 - t) * 4.5))),
		new Voice("coin", "Coin", "Two-note 8-bit pickup", () => Make(0.32, (double t) => 0.5 * Square((t < 0.06) ? 988 : 1319, t) * ((t < 0.06) ? 1.0 : Math.Exp((0.0 - (t - 0.06)) * 9.0)))),
		new Voice("blip", "Blip", "One short 8-bit beep", () => Make(0.07, (double t) => 0.5 * Square(1500.0, t))),
		new Voice("laser", "Laser", "Falling arcade zap", () => Make(0.18, (double t) => 0.5 * (double)Math.Sign(Math.Sin(Math.PI * 2.0 * Sweep(t, 1800.0, 200.0, 0.18))) * Math.Exp((0.0 - t) * 8.0))),
		new Voice("wood", "Wood block", "Hollow knock", () => Make(0.15, (double t) => Partial(t, 700.0, 45.0) + 0.5 * Partial(t, 1650.0, 70.0) + 0.3 * Noise(t) * Math.Exp((0.0 - t) * 300.0))),
		new Voice("thud", "Thud", "Soft low punch", () => Make(0.28, (double t) => Math.Sin(Math.PI * 2.0 * Sweep(t, 150.0, 55.0, 0.25)) * Math.Exp((0.0 - t) * 14.0))),
		new Voice("chime", "Chime", "Three rising notes", () => Make(0.75, (double t) => Note(t, 0.0, 1047.0) + Note(t, 0.08, 1319.0) + Note(t, 0.16, 1568.0))),
		new Voice("zap", "Zap", "Electric buzz", () => Make(0.2, (double t) => 0.6 * Noise(t) * Math.Sin(Math.PI * 2.0 * Sweep(t, 90.0, 40.0, 0.2)) * Math.Exp((0.0 - t) * 12.0))),
		new Voice("drop", "Drop", "Water drop", () => Make(0.18, (double t) => Math.Sin(Math.PI * 2.0 * Sweep(t, 420.0, 1700.0, 0.05)) * Math.Exp((0.0 - t) * 26.0)))
	};

	public static Voice Get(string id)
	{
		return All.FirstOrDefault((Voice v) => v.Id == id) ?? throw new ArgumentException("Unknown sound: " + id);
	}

	private static double[] Make(double seconds, Func<double, double> f)
	{
		int num = (int)(seconds * 44100.0);
		double[] array = new double[num];
		for (int i = 0; i < num; i++)
		{
			array[i] = f((double)i / 44100.0);
		}
		int num2 = 220;
		for (int j = 0; j < Math.Min(num2, num); j++)
		{
			array[num - 1 - j] *= (double)j / (double)num2;
		}
		double num3 = ((IEnumerable<double>)array).Max((Func<double, double>)Math.Abs);
		return array.Select((double v) => num3 > 0.0 ? v / num3 : 0.0).ToArray();
	}

	private static double Partial(double t, double hz, double decay)
	{
		return Math.Sin(Math.PI * 2.0 * hz * t) * Math.Exp((0.0 - t) * decay);
	}

	private static double Square(double hz, double t)
	{
		return Math.Sign(Math.Sin(Math.PI * 2.0 * hz * t));
	}

	private static double Note(double t, double start, double hz)
	{
		if (!(t < start))
		{
			return Partial(t - start, hz, 7.0);
		}
		return 0.0;
	}

	private static double Sweep(double t, double f0, double f1, double d)
	{
		double num = Math.Log(f1 / f0) / d;
		if (!(t < d))
		{
			return f0 * (Math.Exp(num * d) - 1.0) / num + f1 * (t - d);
		}
		return f0 * (Math.Exp(num * t) - 1.0) / num;
	}

	private static double Noise(double t)
	{
		int num = (int)(uint)(t * 44100.0) * -1640531535;
		int num2 = (num ^ (num >>> 15)) * -2048144777;
		return (double)(uint)(num2 ^ (num2 >>> 13)) / 4294967295.0 * 2.0 - 1.0;
	}

	private static double HighPass(double t)
	{
		return 0.5 * (Noise(t) - Noise(t - 2.2675736961451248E-05));
	}

	private static double Sparkle(double t)
	{
		double[] array = new double[5] { 4186.0, 5274.0, 6272.0, 7040.0, 8372.0 };
		double[] array2 = new double[5] { 0.01, 0.04, 0.07, 0.11, 0.16 };
		double num = 0.0;
		for (int i = 0; i < array.Length; i++)
		{
			if (t >= array2[i])
			{
				num += 0.25 * Partial(t - array2[i], array[i], 22.0);
			}
		}
		return num;
	}

	public static byte[] Wav(short[] pcm)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		int num = pcm.Length * 2;
		binaryWriter.Write("RIFF"u8);
		binaryWriter.Write(36 + num);
		binaryWriter.Write("WAVE"u8);
		binaryWriter.Write("fmt "u8);
		binaryWriter.Write(16);
		binaryWriter.Write((short)1);
		binaryWriter.Write((short)1);
		binaryWriter.Write(44100);
		binaryWriter.Write(88200);
		binaryWriter.Write((short)2);
		binaryWriter.Write((short)16);
		binaryWriter.Write("data"u8);
		binaryWriter.Write(num);
		foreach (short value in pcm)
		{
			binaryWriter.Write(value);
		}
		return memoryStream.ToArray();
	}
}
