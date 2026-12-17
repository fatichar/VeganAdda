namespace VeganAdda.Contracts;

public record PhotoFocus(int X, int Y)
{
    public static PhotoFocus Center { get; } = new(50, 50);
}

// Public/member projection: never include private birth details, coordinates, or identity credentials.
public record Person(Guid Id, string Name, string City, string Bio, string Photo, string[] Interests,
    string[] LookingFor, string? Instagram, string? LinkedIn, string? Website, bool Featured,
    bool Saved, string Relationship, bool Demo = false, string Country = "India", string State = "", bool? IsVegan = null, bool VeganVerified = false, int? Age = null, bool IsBirthday = false, string Profession = "", PhotoFocus? PhotoFocus = null, string Gender = "")
{
    public bool VeganStatusUnverified => IsVegan == true && !VeganVerified;
    public string? PhoneNumber { get; init; }
}

public record ProfilePhone(string? Number, bool Shared, bool CanVerify);
public record ProfilePhoneAuthorization(string Uid);
public record ProfilePhoneProof(string GoogleIdToken, string PhoneIdToken);
public record ProfilePhoneVisibility(bool Shared, string? Number = null);

public interface IProfilePhoneApi
{
    Task<ProfilePhone> GetPhone();
    Task<ProfilePhoneAuthorization> AuthorizePhone(FirebaseLoginInput proof);
    Task<ProfilePhone> VerifyPhone(ProfilePhoneProof proof);
    Task<ProfilePhone> SharePhone(ProfilePhoneVisibility visibility);
    Task<ProfilePhone> RemovePhone();
}
public class ProfileInput
{
    public int? BirthYear { get; set; }
    public int? BirthMonth { get; set; }
    public int? BirthDay { get; set; }
    public bool SavePreciseLocation { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string Name { get; set; } = "";
    public string City { get; set; } = "";
    public string Country { get; set; } = "India";
    public string State { get; set; } = "";
    public string Bio { get; set; } = "";
    public string Profession { get; set; } = "";
    public string Gender { get; set; } = "";
    public string Photo { get; set; } = "";
    public PhotoFocus? PhotoFocus { get; set; }
    public string[] Interests { get; set; } = [];
    public string[] LookingFor { get; set; } = ["Friendship"];
    public string? Instagram { get; set; }
    public string? LinkedIn { get; set; }
    public string? Website { get; set; }
    public bool Public { get; set; }
    public bool DefaultAttendeeVisible { get; set; } = true;
    public bool? IsVegan { get; set; }
    public bool VeganStatusUnverified => IsVegan == true && !VeganVerified;
    public bool HasReferrer { get; set; }
    public bool VeganVerified { get; set; }
    public string? ReviewNote { get; set; }
    public string? ReferralCode { get; set; }
    public bool CanRefer { get; set; }
}

public interface IProfilesApi
{
    Task<ProfileInput> GetProfile();
    Task<Person> GetPerson(Guid id);
    /// <summary>The same, by the member's public key (see <see cref="PublicLinks"/>).</summary>
    Task<Person> GetPerson(string key);
    Task<Page<Person>> SearchPeople(DiscoveryInput input);
    Task<Ok> SaveProfile(ProfileInput input);
}
