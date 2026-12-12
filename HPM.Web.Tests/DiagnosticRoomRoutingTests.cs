using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Tests;

public sealed class DiagnosticRoomRoutingTests
{
    [Fact]
    public void Mixed_bill_groups_tests_by_room_and_uses_an_explicit_room_before_the_default()
    {
        var collection = new DiagnosticRoom { Id = 1, Name = "Sample Collection", Location = "Ground Floor" };
        var radiology = new DiagnosticRoom { Id = 2, Name = "Radiology" };
        var ultrasoundRoom = new DiagnosticRoom { Id = 3, Name = "Ultrasound" };
        var ecgRoom = new DiagnosticRoom { Id = 4, Name = "ECG" };
        var cbc = new Service { ID = 101, Name = "CBC", CategoryID = 8 };
        var glucose = new Service { ID = 102, Name = "Glucose", DiagnosticType = DiagnosticTestRouting.Pathology };
        var xray = new Service { ID = 201, Name = "X-Ray", DiagnosticType = DiagnosticTestRouting.Imaging };
        var ultrasound = new Service { ID = 202, Name = "Ultrasound Abdomen", DiagnosticType = DiagnosticTestRouting.Imaging };
        var ecg = new Service { ID = 301, Name = "ECG", DiagnosticType = DiagnosticTestRouting.Procedure };
        var tube = new Service { ID = 401, Name = "Tube", DiagnosticType = DiagnosticTestRouting.Material };
        var categories = new Dictionary<int, ServiceCategory> { [8] = new() { ID = 8, Name = "Lab" } };
        DiagnosticRoomAssignment[] assignments =
        [
            new() { CodePrefix = "PAT", Room = collection },
            new() { CodePrefix = "IMG", Room = radiology },
            new() { CodePrefix = "SPL", Room = ecgRoom },
            new() { ServiceId = ultrasound.ID, Room = ultrasoundRoom }
        ];

        var rooms = DiagnosticRoomRouting.Resolve([cbc, glucose, ultrasound, xray, ecg, tube, xray], categories, assignments);

        Assert.Equal([collection, ultrasoundRoom, radiology, ecgRoom], rooms);
        Assert.Same(ultrasoundRoom, Assert.Single(DiagnosticRoomRouting.Resolve([ultrasound], categories, assignments)));
        Assert.Same(collection, Assert.Single(DiagnosticRoomRouting.Resolve([cbc], categories, assignments)));
        Assert.Empty(DiagnosticRoomRouting.Resolve([xray, tube], categories, []));
    }
}
