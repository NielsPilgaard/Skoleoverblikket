namespace Skoleoverblikket.LoadSeed;

/// <summary>What a Danish school week looks like: lessons per subject and grade, rooms and plausible texts.</summary>
internal static class Content
{
	public const string Madkundskab = "Madkundskab";

	/// <summary>
	/// 45-minute lessons per week, rounded from UVM's vejledende timetal (Data/uvm-timetal). Index 0–9 is the
	/// grade; a special class uses <see cref="SpecialClassLessons"/>.
	/// </summary>
	public static readonly Dictionary<string, int>[] LessonsPerGrade =
	[
		new() { ["Dansk"] = 10, ["Matematik"] = 5, ["Idræt"] = 2, ["Musik"] = 3, ["Billedkunst"] = 3, ["Naturfag"] = 2 },
		new() { ["Dansk"] = 11, ["Matematik"] = 5, ["Kristendomskundskab"] = 2, ["Naturfag"] = 1, ["Idræt"] = 2, ["Musik"] = 2, ["Billedkunst"] = 2 },
		new() { ["Dansk"] = 11, ["Matematik"] = 5, ["Engelsk"] = 1, ["Kristendomskundskab"] = 1, ["Naturfag"] = 1, ["Idræt"] = 2, ["Musik"] = 2, ["Billedkunst"] = 2 },
		new() { ["Dansk"] = 8, ["Matematik"] = 5, ["Engelsk"] = 2, ["Kristendomskundskab"] = 1, ["Historie"] = 1, ["Naturfag"] = 2, ["Idræt"] = 2, ["Musik"] = 2, ["Billedkunst"] = 2, ["Håndværk og design"] = 2 },
		new() { ["Dansk"] = 7, ["Matematik"] = 5, ["Engelsk"] = 2, ["Kristendomskundskab"] = 1, ["Historie"] = 2, ["Naturfag"] = 3, ["Idræt"] = 2, ["Musik"] = 2, ["Billedkunst"] = 2, ["Håndværk og design"] = 2 },
		new() { ["Dansk"] = 7, ["Matematik"] = 5, ["Engelsk"] = 4, ["Kristendomskundskab"] = 1, ["Historie"] = 2, ["Naturfag"] = 2, ["Idræt"] = 2, ["Musik"] = 2, ["Billedkunst"] = 1, ["Håndværk og design"] = 2, [Madkundskab] = 2 },
		new() { ["Dansk"] = 7, ["Matematik"] = 5, ["Engelsk"] = 4, ["Kristendomskundskab"] = 2, ["Historie"] = 2, ["Naturfag"] = 2, ["Idræt"] = 2, ["Musik"] = 1, ["Billedkunst"] = 1, ["Håndværk og design"] = 2, ["Tysk"] = 2, [Madkundskab] = 2 },
		new() { ["Dansk"] = 7, ["Matematik"] = 5, ["Engelsk"] = 3, ["Kristendomskundskab"] = 1, ["Historie"] = 2, ["Geografi"] = 2, ["Biologi"] = 2, ["Fysik/kemi"] = 2, ["Idræt"] = 2, ["Tysk"] = 3 },
		new() { ["Dansk"] = 7, ["Matematik"] = 5, ["Engelsk"] = 3, ["Kristendomskundskab"] = 1, ["Historie"] = 2, ["Geografi"] = 1, ["Biologi"] = 1, ["Fysik/kemi"] = 2, ["Samfundsfag"] = 2, ["Idræt"] = 2, ["Tysk"] = 3 },
		new() { ["Dansk"] = 7, ["Matematik"] = 5, ["Engelsk"] = 3, ["Historie"] = 2, ["Geografi"] = 1, ["Biologi"] = 2, ["Fysik/kemi"] = 3, ["Samfundsfag"] = 2, ["Idræt"] = 2, ["Tysk"] = 3 },
	];

	public static readonly Dictionary<string, int> SpecialClassLessons = new()
	{
		["Dansk"] = 8,
		["Matematik"] = 6,
		["Idræt"] = 2,
		["Naturfag"] = 2,
		["Billedkunst"] = 2,
		["Musik"] = 2,
		["Håndværk og design"] = 2,
	};

	/// <summary>Practical subjects are taught as double lessons.</summary>
	public static readonly HashSet<string> DoubleLessonSubjects = ["Idræt", "Håndværk og design", "Billedkunst", Madkundskab, "Fysik/kemi"];

	/// <summary>Faglokaler: subject → room name. One of each per started 12 classes (Idrætshal, Idrætshal 2, ...).</summary>
	public static readonly Dictionary<string, string> SubjectRooms = new()
	{
		["Idræt"] = "Idrætshal",
		["Musik"] = "Musiklokale",
		["Billedkunst"] = "Billedkunstlokale",
		["Håndværk og design"] = "Sløjdlokale",
		[Madkundskab] = "Skolekøkken",
		["Fysik/kemi"] = "Fysiklokale",
		["Biologi"] = "Biologilokale",
		["Geografi"] = "Biologilokale",
		["Naturfag"] = "Natur/teknologi",
	};

	private static readonly Dictionary<string, string[]> Topics = new()
	{
		["Dansk"] = ["Vi læser højt af klassens fælles bog og taler om personerne.", "Grammatik: navneord og udsagnsord.", "Vi skriver fortællinger med en tydelig begyndelse, midte og slutning.", "Læsebånd: vi læser i egne bøger og skriver læselog.", "Vi arbejder med digte og rim.", "Vi øver stavning af ord med stumme bogstaver.", "Vi ser en kortfilm og analyserer virkemidler."],
		["Matematik"] = ["Vi arbejder med brøker og decimaltal.", "Geometri: vinkler og trekanter.", "Vi øver de fire regningsarter med hovedregning.", "Måling: vi måler og beregner areal i skolegården.", "Statistik: vi laver diagrammer over klassens egne data.", "Problemløsning i grupper.", "Vi arbejder med ligninger og ukendte tal."],
		["Engelsk"] = ["We talk about our hobbies and free time.", "Glosetræning og små dialoger.", "We read a short story and answer questions.", "Vi øver nutid og datid.", "Weather, seasons and clothes."],
		["Tysk"] = ["Wir stellen uns vor: navn, alder og familie.", "Gloser om mad og indkøb.", "Vi øver bøjning af udsagnsord.", "Rollespil: på café i Berlin."],
		["Historie"] = ["Vikingetiden: handel og togter.", "Vi arbejder med kilder fra besættelsen.", "Kanonpunkt: reformationen.", "Industrialiseringen i Danmark.", "Kongerækken og enevælden."],
		["Kristendomskundskab"] = ["Vi læser fortællinger fra Det Gamle Testamente.", "Højtider i de store religioner.", "Filosofi: hvad er et godt venskab?", "Etik: rigtigt og forkert i hverdagen."],
		["Naturfag"] = ["Vi undersøger dyr og planter ved skolens sø.", "Vejret: vi måler temperatur og nedbør.", "Kroppen og sanserne.", "Vand, is og damp: forsøg i klassen.", "Vi bygger små vindmøller."],
		["Geografi"] = ["Pladetektonik og vulkaner.", "Danmarks landskaber efter istiden.", "Befolkning og byer i verden.", "Vi læser kort og bruger koordinater."],
		["Biologi"] = ["Økosystemer i skoven.", "Cellen og dens dele.", "Kroppens organer.", "Evolution og arv."],
		["Fysik/kemi"] = ["Grundstoffer og det periodiske system.", "Elektricitet: vi bygger kredsløb.", "Energiformer og energiomsætning.", "Syrer og baser: forsøg med rødkålssaft."],
		["Samfundsfag"] = ["Demokrati og folketingsvalg.", "Privatøkonomi: budget og løn.", "Medier og fake news.", "Sociale grupper og identitet."],
		["Idræt"] = ["Boldspil: håndbold.", "Redskabsgymnastik.", "Løb og kondition.", "Dans og bevægelse.", "Rundbold udendørs, hvis vejret tillader det."],
		["Musik"] = ["Vi synger fra Skolesangbogen.", "Rytmer på trommer.", "Vi øver til morgensang.", "Sammenspil i band."],
		["Billedkunst"] = ["Akvarel: efterårsbilleder.", "Vi tegner portrætter af hinanden.", "Ler: vi former små figurer.", "Collage af genbrugsmaterialer."],
		["Håndværk og design"] = ["Vi syr en mulepose.", "Træ: vi laver en fuglekasse.", "Vi designer og skitserer vores eget produkt.", "Strik og hækling for begyndere."],
		[Madkundskab] = ["Vi bager boller og lærer om gær.", "Grøntsager i sæson: suppe.", "Hygiejne og køkkenregler.", "Vi laver frokost efter de officielle kostråd."],
	};

	private static readonly Dictionary<string, string[]> Homework = new()
	{
		["Dansk"] = ["Læs 20 minutter hver dag.", "Skriv færdig på din fortælling.", "Læs kapitel 4 i klassens bog."],
		["Matematik"] = ["Lav opgave 1–6 side 34.", "Øv tabellerne.", "Færdiggør arbejdsarket."],
		["Engelsk"] = ["Learn the new words for Friday.", "Read page 12–13."],
		["Tysk"] = ["Lær gloserne til næste time."],
	};

	public static readonly string[] WeekNotes =
	[
		"Husk idrætstøj og håndklæde.",
		"Fredag har vi klassens time om trivsel.",
		"Vi går på biblioteket onsdag. Husk lånerkort.",
		"Torsdag er der forældrekaffe kl. 8.00 i klassen.",
		"Husk regntøj, vi skal ud i naturen tirsdag.",
		"Der er skolefoto mandag.",
		"",
	];

	public static readonly (string Subject, string Body, string Reply)[] ParentMessages =
	[
		("Tandlæge", "Hej. Vores barn skal til tandlæge torsdag kl. 10 og kommer tilbage efter frokost. Venlig hilsen", "Tak for beskeden, det er noteret."),
		("Glemt madpakke", "Hej. Madpakken blev glemt derhjemme i dag. Kan vi bringe den op i frikvarteret?", "Ja, bare aflever den på kontoret."),
		("Spørgsmål til lektier", "Hej. Vi er lidt i tvivl om, hvilke sider der skal læses til fredag?", "Det er side 34–40. God weekend."),
		("Fødselsdag", "Hej. Må vi dele invitationer ud i klassen til fødselsdag næste lørdag?", "Ja, hvis hele klassen eller alle piger/drenge inviteres."),
		("Trivsel", "Hej. Vores barn har været lidt ked af det efter skole. Kan vi tage en snak?", "Tak fordi I skriver. Jeg ringer i morgen eftermiddag."),
		("Afhentning", "Hej. Mormor henter i dag kl. 14. Venlig hilsen", "Det er noteret. Tak."),
		("Ekskursion", "Hej. Skal der medbringes madpakke til turen på onsdag?", "Ja, madpakke og drikkedunk. Vi er hjemme kl. 14."),
	];

	public static readonly string[] ClassChat =
	[
		"Er der nogen, der har set en blå hue med navn i? Den er væk fra garderoben.",
		"Tusind tak for en dejlig skolefest i går!",
		"Husk at aflevere seddel om lejrskole senest fredag.",
		"Vi mangler to forældre til kagebod til motionsdagen. Nogen der kan?",
		"Hvem har lyst til at stå for julehygge i klassen?",
		"Legegrupper starter igen efter ferien. Liste kommer.",
		"Har nogen et ekstra eksemplar af læsebogen, vi kan låne?",
		"Godt nytår til alle! Vi ses mandag.",
	];

	public static readonly (string Subject, string Body)[] Broadcasts =
	[
		("Skolefoto", "Kære forældre. Der er skolefoto næste mandag. Klassebilleder og portrætter tages i løbet af formiddagen."),
		("Motionsdag", "Kære forældre. Fredag er der motionsdag. Eleverne skal have tøj og sko på, der kan løbes i, og en ekstra madpakke."),
		("Julefrokost i klasserne", "Kære forældre. Klasserne holder julefrokost den sidste skoledag før ferien. Skolen slutter kl. 12."),
	];

	public static readonly string[] AbsenceReasons = ["Syg", "Feber", "Ondt i maven", "Forkølet", "Hovedpine", ""];

	public static readonly string[] LeaveReasons = ["Familiebesøg i udlandet", "Bryllup i familien", "Konfirmation", "Familieferie"];

	public static readonly string[] Files =
	[
		"Årsplan", "Elevplan", "Læseplan", "Arbejdsark", "Opgavesæt", "Forældrebrev", "Lejrskole – pakkeliste", "Trivselsundersøgelse",
		"Materialeliste", "Projektbeskrivelse", "Evaluering",
	];

	public static string Topic(Random random, string subject) =>
		Topics.TryGetValue(subject, out var topics) ? Names.Pick(random, topics) : "Vi arbejder videre med forløbet.";

	public static string? HomeworkFor(Random random, string subject) =>
		Homework.TryGetValue(subject, out var items) && random.Next(3) == 0 ? Names.Pick(random, items) : null;
}
