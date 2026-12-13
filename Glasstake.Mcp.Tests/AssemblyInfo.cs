using Xunit;

//The test classes share one recording store (TestFolders.Recordings): RecordingSessionTests asserts that the recording
//it just stopped is the newest one, which fails when StyleTests, GuideExportTests, DirectorToolsTests or
//EditDocumentTests save a recording at the same time (seen on CI). The stdio tests also start real windows. So the
//classes of this assembly run one after another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
