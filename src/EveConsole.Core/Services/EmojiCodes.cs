using System.Text.RegularExpressions;

namespace EveConsole.Services;

/// <summary>
/// The word between two colons that writes each standard emoji, as in <c>:tada:</c>. The words are the ones chat
/// programs already share, so what somebody is used to typing works. One not listed goes by its name.
/// </summary>
public static partial class EmojiCodes
{
    // Emoji, then its codes: the first is the one shown.
    private const string Listed = """
        😀 grinning
        😃 smiley
        😄 smile
        😁 grin
        😆 laughing satisfied
        😅 sweat_smile
        🤣 rofl
        😂 joy
        🙂 slightly_smiling_face slight_smile
        🙃 upside_down_face upside_down
        😉 wink
        😊 blush
        😇 innocent
        🥰 smiling_face_with_3_hearts
        😍 heart_eyes
        🤩 star_struck
        😘 kissing_heart
        😋 yum
        😛 stuck_out_tongue
        😜 stuck_out_tongue_winking_eye
        🤪 zany_face
        😝 stuck_out_tongue_closed_eyes
        🤑 money_mouth_face
        🤗 hugging_face hugs
        🤭 face_with_hand_over_mouth
        🤫 shushing_face
        🤔 thinking_face thinking
        🤐 zipper_mouth_face
        😑 expressionless
        😶 no_mouth
        😏 smirk
        😒 unamused
        🙄 face_with_rolling_eyes rolling_eyes
        😬 grimacing
        😮‍💨 face_exhaling
        😌 relieved
        😔 pensive
        😪 sleepy
        😴 sleeping
        😷 mask
        🤒 face_with_thermometer
        🤕 face_with_head_bandage
        😵 dizzy_face
        🤯 exploding_head
        🤠 face_with_cowboy_hat cowboy
        🥳 partying_face
        😎 sunglasses
        😕 confused
        😟 worried
        🙁 slightly_frowning_face
        😮 open_mouth
        😯 hushed
        😲 astonished
        😳 flushed
        😦 frowning
        😧 anguished
        😨 fearful
        😰 cold_sweat
        😥 disappointed_relieved
        😢 cry
        😭 sob
        😱 scream
        😖 confounded
        😣 persevere
        😞 disappointed
        😓 sweat
        😩 weary
        😤 triumph
        😡 rage
        😠 angry
        🤬 face_with_symbols_on_mouth
        😈 smiling_imp
        👿 imp
        💀 skull
        ☠️ skull_and_crossbones
        💩 poop hankey
        👾 space_invader
        🤖 robot_face robot
        👍 +1 thumbsup
        👎 -1 thumbsdown
        ✌️ v
        🤞 crossed_fingers
        🤟 i_love_you_hand_sign
        🤘 the_horns metal
        👈 point_left
        👉 point_right
        👆 point_up_2
        👇 point_down
        ☝️ point_up
        ✋ hand raised_hand
        🖐️ raised_hand_with_fingers_splayed
        🖖 spock-hand vulcan_salute
        👋 wave
        👏 clap
        🙌 raised_hands
        🤝 handshake
        🙏 pray
        💪 muscle
        🫡 saluting_face o7
        👀 eyes
        🙇 bow
        🤦 facepalm face_palm
        🤷 shrug
        🙋 raising_hand
        🙅 no_good
        🙆 ok_woman
        💁 information_desk_person
        🧑‍🚀 astronaut
        👑 crown
        🎩 tophat
        ❤️ heart
        💯 100
        💢 anger
        💥 boom collision
        💦 sweat_drops
        💨 dash
        💤 zzz
        🐶 dog
        🐱 cat
        🐭 mouse
        🦊 fox_face
        🐻 bear
        🐼 panda_face
        🐯 tiger
        🦁 lion_face
        🐮 cow
        🐷 pig
        🐵 monkey_face
        🙈 see_no_evil
        🙉 hear_no_evil
        🙊 speak_no_evil
        🐴 horse
        🦄 unicorn_face unicorn
        🐝 bee honeybee
        🐛 bug
        🐞 ladybug beetle
        🦎 lizard
        🦖 t-rex
        🐳 whale
        🌲 evergreen_tree
        🍀 four_leaf_clover
        🌞 sun_with_face
        ⭐ star
        🌟 star2
        ⚡ zap
        🔥 fire
        ☀️ sunny
        🌧️ rain_cloud
        🌊 ocean
        🌍 earth_africa
        🌌 milky_way
        🍎 apple
        🌽 corn
        🧀 cheese_wedge
        🍳 fried_egg cooking
        🍟 fries
        🌭 hotdog
        🍜 ramen
        🎂 birthday
        🍰 cake
        ☕ coffee
        🍵 tea
        🍺 beer
        🍻 beers
        🥂 clinking_glasses
        🍷 wine_glass
        🥃 tumbler_glass
        🍸 cocktail
        🧊 ice_cube
        🎉 tada
        🎁 gift
        🏆 trophy
        🥇 first_place_medal
        🥈 second_place_medal
        🥉 third_place_medal
        ⚽ soccer
        🏈 football
        🎯 dart
        🎲 game_die
        🃏 black_joker
        🎰 slot_machine
        🎨 art
        🎬 clapper
        🎧 headphones
        🎶 notes
        🎸 guitar
        🥁 drum_with_drumsticks
        🚀 rocket
        🛸 flying_saucer
        🛰️ satellite
        🚂 steam_locomotive
        🚗 car
        🏎️ racing_car
        🚲 bike
        ⛵ boat sailboat
        🚨 rotating_light
        🗺️ world_map
        🏝️ desert_island
        ⌛ hourglass
        ⏳ hourglass_flowing_sand
        💰 moneybag
        💎 gem
        🔒 lock
        🔓 unlock
        ⚔️ crossed_swords
        🗡️ dagger_knife
        🔫 gun
        💡 bulb
        📱 iphone
        💻 computer laptop
        📷 camera
        📺 tv
        📡 satellite_antenna
        📌 pushpin
        📊 bar_chart
        📈 chart_with_upwards_trend stonks
        📉 chart_with_downwards_trend
        🗑️ wastebasket
        ⚰️ coffin
        🏴‍☠️ pirate_flag
        🏳️ waving_white_flag
        🏁 checkered_flag
        🚩 triangular_flag_on_post
        ✅ white_check_mark
        ☑️ ballot_box_with_check
        ✔️ heavy_check_mark
        ❌ x
        ❎ negative_squared_cross_mark
        ❓ question
        ❔ grey_question
        ❗ exclamation
        ‼️ bangbang
        ⁉️ interrobang
        🚫 no_entry_sign
        🛑 octagonal_sign
        ♻️ recycle
        ➕ heavy_plus_sign
        ➖ heavy_minus_sign
        ➗ heavy_division_sign
        ✖️ heavy_multiplication_x
        🟢 large_green_circle
        🟡 large_yellow_circle
        🟠 large_orange_circle
        🔴 red_circle
        🔵 large_blue_circle
        🟣 large_purple_circle
        🔺 small_red_triangle
        🔻 small_red_triangle_down
        ⬆️ arrow_up
        ⬇️ arrow_down
        ⬅️ arrow_left
        ➡️ arrow_right
        🔄 arrows_counterclockwise
        🔁 repeat
        🆗 ok
        🆕 new
        🆒 cool
        🆘 sos
        🔞 underage
        ℹ️ information_source
        🔕 no_bell
        📢 loudspeaker
        📣 mega
        ☢️ radioactive_sign
        ☣️ biohazard_sign
        """;

    private static readonly Dictionary<string, string> ByCode = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ShownFor = [];

    static EmojiCodes()
    {
        foreach (var line in Listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ');
            ShownFor[parts[0]] = parts[1];
            foreach (var code in parts[1..]) ByCode[code] = parts[0];
        }
        foreach (var e in EmojiCatalog.Groups.SelectMany(g => g.Emojis))
        {
            var code = NotWord().Replace(e.Name, "_");
            ShownFor.TryAdd(e.Emoji, code);
            ByCode.TryAdd(code, e.Emoji);
        }
    }

    /// <summary>The emoji a code writes, without its colons. Null for none.</summary>
    public static string? Of(string code) => ByCode.GetValueOrDefault(code);

    /// <summary>The code an emoji is written with, without its colons.</summary>
    public static string CodeOf(string emoji) => ShownFor.GetValueOrDefault(emoji, "");

    /// <summary>What the code begun could become: those that begin with it, then those with it anywhere in their code or name.</summary>
    public static IReadOnlyList<(string Emoji, string Code)> Beginning(string typed, int most)
    {
        var words = typed.Replace('_', ' ');
        return [.. EmojiCatalog.Groups.SelectMany(g => g.Emojis).DistinctBy(e => e.Emoji).Select(e => (e.Emoji, Code: CodeOf(e.Emoji), e.Name))
            .Select(e => (e.Emoji, Code: ByCode.Where(c => c.Value == e.Emoji && c.Key.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(c => c.Key).FirstOrDefault() ?? e.Code, e.Name))
            .Select(e => (e.Emoji, e.Code, Rank: e.Code.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0
                : e.Code.Contains(typed, StringComparison.OrdinalIgnoreCase) || e.Name.Contains(words, StringComparison.OrdinalIgnoreCase) ? 1 : 2))
            .Where(e => e.Rank < 2).OrderBy(e => e.Rank).ThenBy(e => e.Rank == 0 ? e.Code.Length : 0).Take(most).Select(e => (e.Emoji, e.Code))];
    }

    /// <summary>
    /// The code being typed just before the caret, and where its colon is: from two characters on, at the start or
    /// after something that is no part of a word, so that 19:30 and https://… are only that.
    /// </summary>
    public static (int Start, string Typed)? TypedAt(string text, int caret)
    {
        var i = Math.Min(caret, text.Length) - 1;
        while (i >= 0 && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '+' or '-')) i--;
        if (i < 0 || text[i] != ':' || caret - i < 3) return null;
        return i == 0 || !char.IsLetterOrDigit(text[i - 1]) ? (i, text[(i + 1)..caret]) : null;
    }

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex NotWord();

    /// <summary>Where a text's emojis are, one after another as one piece. They need a font of their own to be in color.</summary>
    public static IReadOnlyList<(int Start, int Length)> In(string text)
    {
        if (text.All(c => c < 0x200B)) return [];
        var found = new List<(int, int)>();
        var parts = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (parts.MoveNext())
        {
            var (at, part) = (parts.ElementIndex, parts.GetTextElement());
            if (!IsEmoji(part)) continue;
            if (found.Count > 0 && found[^1] is var (from, length) && from + length == at) found[^1] = (from, length + part.Length);
            else found.Add((at, part.Length));
        }
        return found;
    }

    private static bool IsEmoji(string part) => part.Contains('\uFE0F') || ShownFor.ContainsKey(part)
        || System.Text.Rune.TryGetRuneAt(part, 0, out var rune) && rune.Value is >= 0x1F000 and < 0x20000;
}
