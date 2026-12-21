using System.Globalization;
using System.Text;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Vaultune.Services;

public sealed record TrackMatch(string SourceId,string Title,string Artist,string? JellyfinItemId,string MatchType);

public sealed class LibraryMatcher
{
    private readonly ILibraryManager _library;
    public LibraryMatcher(ILibraryManager library)=>_library=library;
    public IReadOnlyList<TrackMatch> Match(IReadOnlyList<TrackInfo> tracks)
    {
        var items=_library.GetItemList(new InternalItemsQuery{IncludeItemTypes=[BaseItemKind.Audio]})
            .OfType<Audio>().ToArray();
        var exact=new Dictionary<string,List<Audio>>(StringComparer.Ordinal);
        var fuzzy=new Dictionary<string,List<Audio>>(StringComparer.Ordinal);
        foreach(var item in items)
        {
            var artist=item.Artists?.FirstOrDefault()??"";
            var key=Key(item.Name,artist,item.Album);
            if(!exact.TryGetValue(key,out var exactCandidates))exact[key]=exactCandidates=[];
            exactCandidates.Add(item);
            var loose=Key(item.Name,artist,null);
            if(!fuzzy.TryGetValue(loose,out var list))fuzzy[loose]=list=[];
            list.Add(item);
        }
        var results=new List<TrackMatch>();
        foreach(var track in tracks)
        {
            var key=Key(track.Title,track.Artist,track.Album);
            if(exact.TryGetValue(key,out var exactCandidates)&&exactCandidates.Count==1)
                results.Add(new(track.Id,track.Title,track.Artist,exactCandidates[0].Id.ToString("N"),"exact"));
            else if(exact.TryGetValue(key,out exactCandidates)&&exactCandidates.Count>1)
                results.Add(new(track.Id,track.Title,track.Artist,null,"ambiguous"));
            else if(fuzzy.TryGetValue(Key(track.Title,track.Artist,null),out var candidates)&&candidates.Count==1)
                results.Add(new(track.Id,track.Title,track.Artist,candidates[0].Id.ToString("N"),"title_artist"));
            else results.Add(new(track.Id,track.Title,track.Artist,null,"unmatched"));
        }
        return results;
    }
    private static string Key(string? title,string? artist,string? album)=>Normalize(title)+"|"+Normalize(artist)+"|"+Normalize(album);
    private static string Normalize(string? value)
    {
        var normalized=(value??"").Normalize(NormalizationForm.FormD);
        var sb=new StringBuilder();
        foreach(var ch in normalized)
        {
            if(CharUnicodeInfo.GetUnicodeCategory(ch)==UnicodeCategory.NonSpacingMark)continue;
            if(char.IsLetterOrDigit(ch))sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }
}
