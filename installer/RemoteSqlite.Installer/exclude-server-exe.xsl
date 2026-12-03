<?xml version="1.0" encoding="utf-8"?>
<xsl:stylesheet version="1.0"
                xmlns:xsl="http://www.w3.org/1999/XSL/Transform"
                xmlns:wix="http://schemas.microsoft.com/wix/2006/wi">
  <xsl:output method="xml" indent="yes" />

  <xsl:template match="@*|node()">
    <xsl:copy>
      <xsl:apply-templates select="@*|node()" />
    </xsl:copy>
  </xsl:template>

  <!-- The executable is declared with a stable id in ServerExecutable.wxs. -->
  <xsl:template match="wix:Component[wix:File[contains(@Source, 'RemoteSqlite.Server.exe')]]" />
</xsl:stylesheet>
