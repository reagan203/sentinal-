using System.Text;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.UnitTests.Sandbox;

[Trait("Id", "PL-T31")]
[Trait("Category", "Unit")]
public sealed class TrxParserTests
{
    private const string Trx = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun id="1" name="run" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            <UnitTestResult testId="t1" testName="ProcessPayment_200Payments_PoolReturnsToZero" outcome="Failed">
              <Output>
                <ErrorInfo>
                  <Message>Npgsql.NpgsqlException : The connection pool has been exhausted
        second line</Message>
                </ErrorInfo>
              </Output>
            </UnitTestResult>
            <UnitTestResult testId="t2" testName="ProcessPayment_LeakFlagOff_Accepted" outcome="Passed" />
            <UnitTestResult testId="t3" testName="Skipped_One" outcome="NotExecuted" />
          </Results>
          <TestDefinitions>
            <UnitTest name="ProcessPayment_200Payments_PoolReturnsToZero" id="t1">
              <TestMethod className="PaymentsApi.Tests.PaymentProcessorTests" name="ProcessPayment_200Payments_PoolReturnsToZero" />
            </UnitTest>
            <UnitTest name="ProcessPayment_LeakFlagOff_Accepted" id="t2">
              <TestMethod className="PaymentsApi.Tests.PaymentProcessorTests" name="ProcessPayment_LeakFlagOff_Accepted" />
            </UnitTest>
          </TestDefinitions>
        </TestRun>
        """;

    [Fact]
    public void Parse_MixedOutcomes_CountsAndFullyQualifiedFailure()
    {
        var summary = TrxParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Trx)));

        summary.Passed.ShouldBe(1);
        summary.Failed.ShouldBe(1);
        summary.Skipped.ShouldBe(1);
        summary.Failures.ShouldHaveSingleItem().ShouldBe(
            ("PaymentsApi.Tests.PaymentProcessorTests.ProcessPayment_200Payments_PoolReturnsToZero",
             "Npgsql.NpgsqlException : The connection pool has been exhausted"));
    }

    [Fact]
    public void Parse_DoctypeDeclared_Refused() =>
        Should.Throw<System.Xml.XmlException>(() =>
            TrxParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>"))));
}
