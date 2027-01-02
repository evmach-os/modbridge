using ModBridge.Coop.Rules;
using Xunit;

namespace ModBridge.Coop.Tests;

public class RoomGameTests
{
    private static readonly (string, string) Souls = ("souls-1", "souls"), Evil = ("evil-1", "evil"), Other = ("x-1", "sem co-op");

    private static RoomGame Room(string game) => new(game, g => g is "souls" or "evil");

    [Fact]
    public void TheRoom_FollowsTheGameOpenedLast_EvenWithTheOldOneStillClosing()
    {
        var room = Room("evil");
        Assert.Equal("evil-1", room.Look([Evil], null));
        Assert.Equal("souls-1", room.Look([Evil, Souls], null));
        Assert.Equal("souls-1", room.Look([Souls], null));
        Assert.Equal("souls", room.Game);
        Assert.Null(room.Look([], null));
        Assert.Equal("souls", room.Game); // fechou: continua a sala dele, até outro abrir
        Assert.Equal("evil-2", room.Look([("evil-2", "evil")], null));
    }

    [Fact]
    public void WhatWasAlreadyOpen_AndWhatHasNoCoop_DoNotTakeTheRoom()
    {
        var room = Room("evil");
        Assert.Null(room.Look([Souls], null));
        Assert.Null(room.Look([Souls, Other], null));
        Assert.Equal("evil", room.Game);
    }

    [Fact]
    public void AGuest_WithTheGameClosed_GoesWithTheHost()
    {
        var room = Room("evil");
        Assert.Equal("evil-1", room.Look([Evil], "souls"));
        Assert.Equal("evil", room.Game); // ainda jogando: ninguém troca por ele
        Assert.Null(room.Look([], "souls"));
        Assert.Equal("souls", room.Game);
        Assert.Null(room.Look([], "sem co-op"));
        Assert.Equal("souls", room.Game);
        Assert.Equal("souls-1", room.Look([Souls], "souls"));
    }

    [Fact]
    public void AGuest_WhoOpensTheNextGameFirst_KeepsIt()
    {
        var room = Room("evil");
        room.Look([Evil], "evil");
        Assert.Equal("souls-1", room.Look([Souls], "evil"));
        Assert.Equal("souls-1", room.Look([Souls], "evil"));
    }
}
