using GrandResorts;
using Microsoft.AspNetCore.Http;
using System.Text.Json;

namespace MatGame.Tests;

public class ResortTests
{
    private static JsonElement View(IResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value, JsonSerializerOptions.Web);

    [Fact]
    public void Rooms_protect_seats_and_finish_after_sixteen_rounds()
    {
        var module = new ResortsModule();
        var state = View(module.Handle(new("create",null,null,"Mia",0)));
        var code = state.GetProperty("code").GetString();
        var keys = new List<string?> { state.GetProperty("ticket").GetString() };
        for (var i = 1; i < 4; i++)
        {
            state = View(module.Handle(new("join",code,null,"Gast",0)));
            keys.Add(state.GetProperty("ticket").GetString());
        }
        int Revision() => state.GetProperty("revision").GetInt32();
        JsonElement Run(string action,int id,int rev) => View(module.Handle(new(action,code,keys[id],null,rev)));
        state = Run("start",0,Revision());
        var first = Revision();
        Assert.Equal(first, Run("roll",1,first).GetProperty("revision").GetInt32());
        for (var turn = 0; turn < 64; turn++)
        {
            var id = turn % 4;
            Assert.Equal(id,state.GetProperty("active").GetInt32());
            var before = Revision();
            state = Run("roll",id,before);
            Assert.Equal(before+1,Revision());
            Assert.Equal(Revision(), Run("roll",id,before).GetProperty("revision").GetInt32());
            if (state.GetProperty("phase").GetString()=="offer")
                state = Run("offer",id,Revision());
        }
        Assert.Equal("end",state.GetProperty("phase").GetString());
        Assert.All(state.GetProperty("players").EnumerateArray(), p => Assert.True(p.GetProperty("cash").GetInt32() >= 0));
        Assert.All(state.GetProperty("stars").EnumerateArray(), v => Assert.InRange(v.GetInt32(),0,4));
    }
}
