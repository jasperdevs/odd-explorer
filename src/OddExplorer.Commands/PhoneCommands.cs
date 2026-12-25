using Odd.Commands;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Shell;

namespace OddExplorer.Commands;

/// <summary>What is on a phone or a camera, and copying out of it. Nothing on it is ever changed.</summary>
internal sealed class PhoneCommands(Home home)
{
    public Command Phone => new("phone PLACE...", "Lists what is on a phone or camera, or copies it. places shows their names.", RunAsync)
    {
        Options = [new("-o, --output FOLDER", "copy it into this folder. Folders come with all that is in them"), FileCommands.IfExists, Option.Yes, Option.DryRun, Option.Json, Option.Quiet],
        Examples = ["phone \"Pixel 7\"", "phone \"Pixel 7/Internal storage/DCIM/Camera\"", "phone \"Pixel 7/Internal storage/DCIM\" -o Pictures"],
    };

    private Phones All => home.Phones ?? Phones.Current;

    internal static string NameOf(Phone phone) => phone.Name.Length > 0 ? phone.Name.Replace('/', '_').Replace('\\', '_') : phone.Kind == PhoneKind.Camera ? "Camera" : "Phone";

    private Task RunAsync(Run run) => Task.Run(async () =>
    {
        var connected = All.Connected();
        var places = new List<(string Typed, Phone Phone, string Inside)>();
        foreach (string typed in run.Words)
        {
            string place = typed.Replace('\\', '/').Trim('/');
            if (connected.FirstOrDefault(one => NameOf(one) is var name && place.StartsWith(name, StringComparison.CurrentCultureIgnoreCase) && (place.Length == name.Length || place[name.Length] == '/')) is not { } phone)
                Working.NotDone(run, typed, "not-found", "No phone or camera with this name is connected.");
            else if (phone.Folder is { } folder)
                Working.NotDone(run, typed, "other", $"Here it is a folder that list and copy can use: {folder}");
            else
                places.Add((typed, phone, place[NameOf(phone).Length..].Trim('/')));
        }

        if (run.Value("--output") is { } output && places.Count > 0)
            await CopyAsync(run, places, Working.Target(run, output)).ConfigureAwait(false);
        else if (run.Value("--output") is null)
            places.ForEach(place => List(run, place.Typed, place.Phone, place.Inside));
    }, run.Stop);

    private void List(Run run, string typed, Phone phone, string inside)
    {
        try
        {
            string folder = Phones.Join(NameOf(phone), inside).TrimEnd('/');
            foreach (var item in All.Read(phone.Id, inside, run.Stop).OrderBy(item => !item.IsFolder).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                run.Result(new FileRow($"{folder}/{item.Name}", item.Name, folder, Kinds.Name(item.IsFolder ? FileKind.Folder : FileKinds.OfName(item.Name)), item.IsFolder, item.Size < 0 ? null : item.Size,
                    Say.Moment(item.Modified ?? default), Say.Moment(item.Created ?? default), item.IsHidden ? true : null), RowJson.Rows.FileRow, one => one.Path);
        }
        catch (PhoneException ex) { NotDone(run, typed, ex); }
    }

    private async Task CopyAsync(Run run, List<(string Typed, Phone Phone, string Inside)> places, string target)
    {
        var groups = new List<(Phone Phone, string Inside, List<PhoneItem> Items)>();
        foreach (var (typed, phone, inside) in places)
        {
            try
            {
                // All of a phone is what is on it: the phone itself is no folder.
                int cut = inside.LastIndexOf('/');
                string parent = cut < 0 ? "" : inside[..cut];
                var found = All.Read(phone.Id, parent, run.Stop);
                List<PhoneItem> items = inside.Length == 0 ? [.. found] : found.FirstOrDefault(item => item.Name == inside[(cut + 1)..]) is { } one ? [one] : throw new PhoneException(PhoneTrouble.Missing);
                if (groups.Find(group => group.Phone == phone && group.Inside == parent) is { Items: { } known })
                    known.AddRange(items.Where(item => !known.Contains(item)));
                else
                    groups.Add((phone, parent, items));
            }
            catch (PhoneException ex) { NotDone(run, typed, ex); }
        }

        if (groups.Count == 0)
            return;
        if (run.Has("--dry-run"))
        {
            foreach (var (phone, inside, items) in groups)
                foreach (var item in items)
                    Working.Done(run, Of(phone, inside, item.Name), Path.Join(target, Names.Free(target, LooseNames.Clean(item.Name), item.IsFolder)));
            run.Note("Nothing was changed.");
            return;
        }

        var choice = FileCommands.Chosen(run);
        await using var jobs = home.Jobs();
        if (Working.Look(target) is null)
            await Working.MakeTargetAsync(run, jobs, target).ConfigureAwait(false);
        foreach (var (phone, inside, items) in groups)
            using (var source = new PhoneSource(phone.Id, inside, items, All))
                await Working.ReceiveAsync(run, home, source, target, async folder =>
                {
                    foreach (var problem in folder.Problems)
                    {
                        var (error, message) = Say.Why(problem.Why);
                        Working.NotDone(run, Of(phone, inside, problem.Name), error, message);
                    }

                    if (folder.Results.Count == 0)
                        return;
                    var job = jobs.Arrive(folder.Results, target, new JobOptions(choice));
                    await Working.FollowAsync(run, job, ifExists: choice).ConfigureAwait(false);
                    foreach (string result in job.Results)
                        Working.Done(run, null, result);
                }).ConfigureAwait(false);
    }

    private static string Of(Phone phone, string inside, string name) => Phones.Join(Phones.Join(NameOf(phone), inside).TrimEnd('/'), name);

    private static void NotDone(Run run, string typed, PhoneException problem)
    {
        var (error, message) = problem.Why switch
        {
            PhoneTrouble.Locked => Say.Why(LooseTrouble.Locked),
            PhoneTrouble.Gone => Say.Why(LooseTrouble.Away),
            PhoneTrouble.NoAnswer => Say.Why(LooseTrouble.NoAnswer),
            PhoneTrouble.Missing => ("not-found", "There is nothing with this name on it."),
            _ => ("not-read", "It could not be read.")
        };
        Working.NotDone(run, typed, error, message);
    }
}
