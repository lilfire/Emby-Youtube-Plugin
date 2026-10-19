using System.Reflection;
using System.Security.Cryptography;

namespace Emby.YouTubePlugin;

// Emby 4.10.1.0 native discovery chain. Verify before extending the request
// scope: categories and iterator bodies are sources, not just the HTTP handler.
internal static class PersonalYouTubeDiscoveryContract
{
    internal static void Verify(Assembly api)
    {
        string Hash(MethodBase method) => Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        IEnumerable<Type> Tree(Type type) => new[] { type }.Concat(type.GetNestedTypes(flags).SelectMany(Tree));
        var movies = api.GetType("Emby.Api.Movies.MoviesService", true)!;
        var actual = Tree(movies).SelectMany(type => type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
            .Where(method => method.GetMethodBody() != null).Select(Hash).ToHashSet();
        var expected = new HashSet<string> {
            "067CBF14320CA0488AEFC633DB7E2C950754AC0E6E0D3275702F2D7162386CBB",
            "09D82180C0F735DA9E3FF0D444A00393C804D26A4C12124C4FF9812B7C8469B8",
            "0B700FA27CE263A8E42BAE483ECD7C27DB2E5A2C2AA13E7E6886B5146702328E",
            "153F22B8BDE6DA6A6EF26ACE626BDBB8979C8A43D96B88F2F741D0F530FEBAF1",
            "24A3FDDF6953C32B195978C4BE9E56A214B3BE183A781CB5177C7A67356B24A1",
            "251D0CD0B49BFA04FC265B21798FCE963D0519DAEBE7C95DC092590478FB9A29",
            "2B5005BBDAD9A851BF54E4D4C7302136F5385B205ED965D0367CBCA187204656",
            "3147656800E2C89097A17CDD8AD86F40106372E40659EDE3772EC4B7576A702D",
            "3907CFD7E8D536732AADAAA5544F3012DC2439FCBD83742E84E463DD3DE37346",
            "391E837626C39CD37ADEA9643D1F3ED65DA54CF79E013111D14E75136F458D7C",
            "3CB976F6E35272B69D133F7B886C1D4406C7DD6DF854E728893E6C677D453552",
            "42E7C0E9CB9F6663DE2CFF0E497C52C959D015C23118C204D5C712ED57552A0D",
            "4B446A9C854DD8BCD8307E60B192A2DEEEDE2E9AB3B745C13B74E6CFDE4AEEA0",
            "50041F1F89937AD99B8FCD6370471F81E4CB0CCACECC66F8D974A7E745E2D97B",
            "5098CD075BC9A03869CC1542C0283FC3FC605B2F719A56BCDA08AC1032088DF9",
            "51655257FF1DD2F2B2D839E1A247FD45C9592BE94DB32F75ED56E7F45750FA43",
            "5CE92A2C86F35528C597B47A511AF98EB07ED66A765DF0BDD3665C5304F39FA5",
            "5E91BAE27155D4EB5953DAE92C0AC5F1D041AEF0CABAB92464E6C5EC528C4214",
            "6513941682BC7B00C38BA4421B79881A90B07E897D5D94AF9D1BCF09CAD205F6",
            "684888C0EBB17F374298B65EE2807526C066094C701BCC7EBBE1C1095F494FC1",
            "710C0585B4973373D3DCC8753220E9D22EE35C864D757DA2E8231A87677193EF",
            "74161CFD24BEE8665B9104B6FD9D4A2896A55CEFC29922B0CAE0A5F9506535DA",
            "75EB22844F7F1DE3001869C06012FA68363533BDEE7845ACC00E0D8C65BABF49",
            "7AB32F853C55E2E71E740F3881D195CC49FA571F0D85E5A7988DEF52615094C2",
            "7B5B24654DA5CD4EBF7CE3E34EE09249A9C1621328A906025AC033A6A8B6EDC5",
            "916878030CCDD7FE177A07675ADEA69EB68EA21B3B7D53AE0F8B80778FF6831C",
            "92DBF2BF56820C06E20E7AB84003434362E88E2CCA69DD2F57726C515F9CB39A",
            "94DFAA46C5A96FC4134955899B5EC9732E18B312CACB99FA4CE74AF0B4FA20AE",
            "B49B755BD3F30CAA454FCDCF64545F3ADF02599286BB44E33D1308B8364DC311",
            "DE019F8C0C46F953E58BCDD71481079D3C65A37514393DBC1286FB3B459FBC1C",
            "DF0B862FB49E0DCACFEE281D84BACA421A975391EA3EA203F579BE84033A2ACE",
        };
        if (!actual.SetEquals(expected)) throw new InvalidOperationException("Unverified recommendation sources.");
        void Check(string type, string method, string dto, string expectedHash)
        {
            var target = api.GetType(type, true)!.GetMethod(method, flags, null, new[] { api.GetType(dto, true)! }, null)!;
            if (Hash(target) != expectedHash) throw new InvalidOperationException("Unverified discovery handler.");
        }
        Check("Emby.Api.UserLibrary.TagService", "Get", "Emby.Api.UserLibrary.GetArtistPrefixes", "9ED079D72F1678730F17F5281E15FB8D2606442497A1CE54A89F8E29AF8DFDBB");
        var personItems = api.GetType("Emby.Api.UserLibrary.PersonsService", true)!.GetMethods(flags).Single(method => method.Name == "GetItems");
        var slim = api.GetType("Emby.Api.UserLibrary.BaseItemsByNameService`1", true)!.GetMethods(flags).Single(method => method.Name == "GetResultSlim");
        if (Hash(personItems) != "2021FE32E891DD881E3DE907B74CE89B465463996D42FD581487A72C12F0AA17"
            || Hash(slim) != "62BA5C999EE293716ADFDB314AB6DDAD301065180DAADA4322BB4BB390DB5DEE")
            throw new InvalidOperationException("Unverified person sources.");
        Check("Emby.Api.UserLibrary.TagService", "Get", "Emby.Api.UserLibrary.GetYears", "7B0E4E3BF5B01FD6AD3BFEA6692EC9F44AB76E2236D1A718F820E89E485486FA");
        Check("Emby.Api.UserLibrary.OfficialRatingService", "Get", "Emby.Api.UserLibrary.GetOfficialRatings", "4D536BF33801DD3FB55D244CE8505C52B8E317F828738FFA2A28FE1C8A8F0742");
        Check("Emby.Api.UserLibrary.PersonsService", "Get", "Emby.Api.UserLibrary.GetPersons", "7E0EFB65F814422D0BFE75278ECF42E4C90B6D48E6F005878E4F711E3F68A694");
        Check("Emby.Api.UserLibrary.PersonsService", "Get", "Emby.Api.UserLibrary.GetPerson", "BE3E61DF48301C726F820A89A5735B1596D9AF4E144760C45E9DDC22B8563493");
        Check("Emby.Api.UserLibrary.PersonsService", "GetItem", "Emby.Api.UserLibrary.GetPerson", "381AEA5BB57C3DF2D1328EF4B5B550B26F0F589C5752AFEB5CCC536E63630FB7");
        var ArtistsServiceHashes = new HashSet<string> {
            "0B68E89C6157A9A2D5A0E4F821240E745006CD31D25AA85065D034099B08D8DF",
            "2263C793CB84478B3923E280BCE07EDC13D41A45F3DDB1720864214AAEE2D409",
            "3D907E21684A95DE07A802A84D5389ECB3E72B9A59509349C83473D4452A6827",
            "462D4A27CB32382871313A20979506F564CF2824D7E1F8408B565DF7D9C7FD6F",
            "5E14D0D281A1254BA4BC35B1C8A7831EC7D36C6029AE75714B3EA9D37E385626",
            "7144BFCD4ADF753E1A07F69BB0A6C9A056EBBCA2EF61CEC6D4C685EAA9E6DD6B",
        };
        if (!Tree(api.GetType("Emby.Api.UserLibrary.ArtistsService", true)!).SelectMany(type => type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
            .Where(method => method.GetMethodBody() != null).Select(Hash).ToHashSet().SetEquals(ArtistsServiceHashes))
            throw new InvalidOperationException("Unverified music sources.");
        var MusicGenresServiceHashes = new HashSet<string> {
            "241C1FAA7B19B3B10032CE9BD3B581E8C40C0063453149DE880B61253DC41D4A",
            "332AECBC46D23DF6CF29664ED5ADE6ADDE5D6A40E2787A8B886CE131DF8380CC",
            "826532A1355877731266DF11DFD1B0D7FBF81D9D77E236A97A8F4D61ED7D90F6",
            "99E8F1FF46528B2D9708A327BAEB0F7B4FE2455DCCAC60BDED84324D3BD9846D",
            "E8C7BC982CD4413C16D3036C3F6A175987A923E0E5EB0EE56E4910C5196F708E",
        };
        if (!Tree(api.GetType("Emby.Api.UserLibrary.MusicGenresService", true)!).SelectMany(type => type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
            .Where(method => method.GetMethodBody() != null).Select(Hash).ToHashSet().SetEquals(MusicGenresServiceHashes))
            throw new InvalidOperationException("Unverified music sources.");
        Check("Emby.Api.UserLibrary.PersonsService", "Get", "Emby.Api.UserLibrary.GetPersonCredits", "0176CBAA65695A3C378650E78E93252D8DF0CB7C3F8F612AABC07DEEA4EBFBB5");
        var credits = api.GetType("Emby.Api.UserLibrary.PersonsService", true)!.GetNestedTypes(flags)
            .Single(type => type.Name == "<Get>d__6").GetMethod("MoveNext", flags)!;
        if (Hash(credits) != "F602E9DBC29258A1752C1294804F6A4A61F92F029DF7F63ED72E691069C5482C")
            throw new InvalidOperationException("Unverified credits source.");
    }
}
