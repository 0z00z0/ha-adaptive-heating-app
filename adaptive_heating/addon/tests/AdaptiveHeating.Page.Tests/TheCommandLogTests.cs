using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.Page.Settings;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The command log is how a person finds out what the heating told a room and why, so a line has to carry both.</summary>
public sealed class TheCommandLogTests
{
	private static readonly DateTimeOffset Noon = new(2026, 12, 29, 12, 0, 0, TimeSpan.FromHours(1));

	[Fact]
	public async Task A_command_is_one_line_in_its_rooms_file_with_the_reason_and_rounded_numbers()
	{
		DirectoryInfo folder = Directory.CreateTempSubdirectory("adaptive-heating-command-log");

		try
		{
			await using AnOpenConnection open = await AnOpenConnection.StartAsync();
			RoomSlice room = ACabin.WithOneRoom().Rooms.Single();
			Thermostats thermostats = Sending(open, folder.FullName, on: true, room);

			using (Thermostats.Because("pass over the rooms", "Away"))
				await thermostats.HoldTemperatureAsync(ACabin.Thermostat, 18.456, TimeSpan.FromSeconds(1800.4), CancellationToken.None);

			string[] lines = File.ReadAllLines(Path.Combine(folder.FullName, CommandLog.SafeName(room.Id), ACabin.Thermostat + ".log"));

			Assert.Equal($"# {room.Name}", lines[0]);
			Assert.Equal(2, lines.Length);
			Assert.Equal(
				$"2026-12-29T12:00:00.000+01:00 reason=pass over the rooms state=Away action={HeatingActions.Domain}.{HeatingActions.HoldTemperature} "
				+ "temperature=18.46 duration=1800 outcome=called",
				lines[1]);
		}
		finally
		{
			folder.Delete(recursive: true);
		}
	}

	[Fact]
	public async Task Nothing_is_written_while_the_setting_is_off()
	{
		DirectoryInfo folder = Directory.CreateTempSubdirectory("adaptive-heating-command-log");

		try
		{
			await using AnOpenConnection open = await AnOpenConnection.StartAsync();
			RoomSlice room = ACabin.WithOneRoom().Rooms.Single();
			Thermostats thermostats = Sending(open, folder.FullName, on: false, room);

			await thermostats.ReturnToTargetAsync(ACabin.Thermostat, CancellationToken.None);

			// The control: the call went out, so an empty folder is the switch and not a call that never happened.
			Assert.Single(open.Core.Calls);
			Assert.Empty(folder.GetFileSystemInfos());
		}
		finally
		{
			folder.Delete(recursive: true);
		}
	}

	private static Thermostats Sending(AnOpenConnection open, string folder, bool on, RoomSlice room) =>
		new(
			open.Api,
			new CommandLog(folder, () => on, NullLogger<CommandLog>.Instance),
			thermostat => thermostat == room.Thermostat ? room : null,
			() => Noon);
}
